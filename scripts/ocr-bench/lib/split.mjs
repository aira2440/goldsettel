import fs from 'node:fs';
import path from 'node:path';
import {
  CliError,
  REPO_ROOT,
  SYNTHETIC_DIR,
  blocker,
  canonicalHash,
  compareCodeUnits,
  isOutsideOrGitIgnored,
  readJsonFile,
  sha256Bytes,
  sha256Text,
  stableStringify,
} from './common.mjs';

export const DATASET_SCHEMA = 'goldsettle-ocr-bench-dataset-v1';
export const SPLIT_SCHEMA = 'goldsettle-ocr-bench-split-v1';
export const REQUIRED_FIELDS = ['tracking', 'amount', 'unit'];
const HEX64 = /^[0-9a-f]{64}$/;
const ALLOWED_SPLITS = new Set(['tune', 'test']);

function isNonEmptyString(value) {
  return typeof value === 'string' && value.length > 0 && value.trim() === value;
}

function assertSafeRelativeInput(input) {
  if (!isNonEmptyString(input) || input.includes('\\') || path.posix.isAbsolute(input)) {
    throw new CliError('DATASET_INPUT_PATH_INVALID', 'dataset sample input must be a safe relative POSIX path');
  }
  const parts = input.split('/');
  if (parts.some((part) => part === '' || part === '.' || part === '..')) {
    throw new CliError('DATASET_INPUT_PATH_INVALID', 'dataset sample input escapes the dataset directory');
  }
}

export function manifestToText(manifest) {
  return stableStringify(manifest, 2) + '\n';
}

export function loadDataset(datasetArg = 'synthetic') {
  let datasetDir;
  let source;
  if (!datasetArg || datasetArg === 'synthetic') {
    datasetDir = SYNTHETIC_DIR;
    source = 'builtin-synthetic';
  } else {
    const resolved = path.resolve(datasetArg);
    if (!isOutsideOrGitIgnored(resolved, REPO_ROOT)) {
      throw new CliError(
        'DATASET_PATH_NOT_ALLOWED',
        'a local dataset directory must be outside the repository or at a git-ignored path',
      );
    }
    datasetDir = resolved;
    source = 'local-dataset-dir';
  }
  const datasetPath = path.join(datasetDir, 'dataset.json');
  const parsed = readJsonFile(datasetPath, 'dataset.json');
  return { datasetDir, source, datasetPath, dataset: parsed.value, datasetHash: parsed.sha256 };
}

export function validateDataset(dataset, datasetDir) {
  if (!dataset || typeof dataset !== 'object' || Array.isArray(dataset)) {
    throw new CliError('DATASET_INVALID', 'dataset.json must be a JSON object');
  }
  if (dataset.schema !== DATASET_SCHEMA) {
    throw new CliError('DATASET_INVALID', `dataset schema must be ${DATASET_SCHEMA}`);
  }
  if (!isNonEmptyString(dataset.datasetId) || !isNonEmptyString(dataset.datasetVersion)) {
    throw new CliError('DATASET_INVALID', 'dataset id and version must be non-empty strings');
  }
  if (typeof dataset.synthetic !== 'boolean') {
    throw new CliError('DATASET_INVALID', 'dataset synthetic flag must be boolean');
  }
  if (!Array.isArray(dataset.fields) || stableStringify([...dataset.fields].sort()) !== stableStringify([...REQUIRED_FIELDS].sort())) {
    throw new CliError('DATASET_INVALID', 'dataset fields must be tracking, amount and unit');
  }
  const cfg = dataset.splitConfig;
  if (!cfg || typeof cfg !== 'object') {
    throw new CliError('DATASET_INVALID', 'dataset splitConfig is required');
  }
  if (cfg.algorithm !== 'stratified-payment-group-sha256-v1') {
    throw new CliError('DATASET_INVALID', 'unsupported splitConfig algorithm');
  }
  if (!isNonEmptyString(cfg.seed)) {
    throw new CliError('DATASET_INVALID', 'splitConfig.seed must be a non-empty string');
  }
  if (cfg.groupKey !== 'paymentGroup') {
    throw new CliError('DATASET_INVALID', 'splitConfig.groupKey must be paymentGroup');
  }
  if (stableStringify(cfg.strata) !== stableStringify(['bank', 'form', 'quality'])) {
    throw new CliError('DATASET_INVALID', 'splitConfig.strata must be bank, form and quality');
  }
  if (!cfg.ratio || !Number.isInteger(cfg.ratio.tune) || !Number.isInteger(cfg.ratio.test)
      || cfg.ratio.tune < 1 || cfg.ratio.test < 1) {
    throw new CliError('DATASET_INVALID', 'splitConfig.ratio must contain positive integer tune/test weights');
  }
  if (!Array.isArray(dataset.samples) || dataset.samples.length === 0) {
    throw new CliError('DATASET_INVALID', 'dataset must contain at least one sample');
  }

  const seenIds = new Set();
  const inputOwners = new Map();
  const samples = [];
  for (const raw of dataset.samples) {
    if (!raw || typeof raw !== 'object' || Array.isArray(raw)) {
      throw new CliError('DATASET_INVALID', 'dataset sample must be an object');
    }
    const { id, paymentGroup, input, inputSha256, truth, strata } = raw;
    if (!isNonEmptyString(id) || !isNonEmptyString(paymentGroup)) {
      throw new CliError('DATASET_INVALID', 'sample id and paymentGroup must be non-empty strings');
    }
    if (seenIds.has(id)) {
      throw new CliError('DATASET_DUPLICATE_SAMPLE', `duplicate sample id: ${id}`);
    }
    seenIds.add(id);
    assertSafeRelativeInput(input);
    if (typeof inputSha256 !== 'string' || !HEX64.test(inputSha256)) {
      throw new CliError('DATASET_INVALID', `sample ${id} inputSha256 must be a 64-char lowercase SHA-256`);
    }
    if (!truth || typeof truth !== 'object' || Array.isArray(truth)
        || stableStringify(Object.keys(truth).sort()) !== stableStringify([...REQUIRED_FIELDS].sort())
        || !REQUIRED_FIELDS.every((key) => isNonEmptyString(truth[key]))) {
      throw new CliError('DATASET_INVALID', `sample ${id} truth must contain non-empty tracking, amount and unit`);
    }
    if (!strata || typeof strata !== 'object' || Array.isArray(strata)
        || !['bank', 'form', 'version', 'quality', 'channel'].every((key) => isNonEmptyString(strata[key]))) {
      throw new CliError('DATASET_INVALID', `sample ${id} strata must contain bank, form, version, quality and channel`);
    }
    if (!['supported', 'duplicate', 'eligible'].every((key) => typeof raw[key] === 'boolean')) {
      throw new CliError('DATASET_INVALID', `sample ${id} supported, duplicate and eligible must be booleans`);
    }
    const inputFile = path.resolve(datasetDir, input);
    const rel = path.relative(path.resolve(datasetDir), inputFile);
    if (rel.startsWith('..') || path.isAbsolute(rel)) {
      throw new CliError('DATASET_INPUT_PATH_INVALID', `sample ${id} input escapes the dataset directory`);
    }
    let bytes;
    try {
      bytes = fs.readFileSync(inputFile);
    } catch {
      throw new CliError('DATASET_INPUT_MISSING', `sample ${id} input file is missing`);
    }
    const actualHash = sha256Bytes(bytes);
    if (actualHash !== inputSha256) {
      throw new CliError('DATASET_INPUT_HASH_MISMATCH', `sample ${id} input bytes do not match inputSha256`);
    }
    const previousGroup = inputOwners.get(inputSha256);
    if (previousGroup && previousGroup !== paymentGroup) {
      throw new CliError(
        'DATASET_IDENTITY_CONFLICT',
        `identical input bytes appear in different payment groups (samples involving ${id})`,
      );
    }
    inputOwners.set(inputSha256, paymentGroup);
    samples.push({
      id,
      paymentGroup,
      input,
      inputSha256,
      inputBytes: bytes.length,
      truth: { ...truth },
      strata: { ...strata },
      supported: raw.supported,
      duplicate: raw.duplicate,
      eligible: raw.eligible,
    });
  }
  samples.sort((a, b) => compareCodeUnits(a.id, b.id));
  return samples;
}

export function computeDatasetDigests(samples) {
  return {
    labelDigest: canonicalHash(samples.map((s) => ({
      id: s.id,
      paymentGroup: s.paymentGroup,
      input: s.input,
      inputSha256: s.inputSha256,
      truth: s.truth,
      strata: s.strata,
      supported: s.supported,
      duplicate: s.duplicate,
      eligible: s.eligible,
    }))),
    inputSetDigest: canonicalHash(samples.map((s) => ({ id: s.id, inputSha256: s.inputSha256 }))),
    truthDigest: canonicalHash(samples.map((s) => ({ id: s.id, truth: s.truth }))),
  };
}

function primaryStratum(groupSamples) {
  const first = [...groupSamples].sort((a, b) => compareCodeUnits(a.id, b.id))[0];
  return {
    bank: first.strata.bank,
    form: first.strata.form,
    quality: first.strata.quality,
  };
}

export function buildSplitManifest(dataset, samples, datasetHash) {
  const digests = computeDatasetDigests(samples);
  const cfg = dataset.splitConfig;
  const groups = new Map();
  for (const sample of samples) {
    if (!groups.has(sample.paymentGroup)) groups.set(sample.paymentGroup, []);
    groups.get(sample.paymentGroup).push(sample);
  }

  const byStratum = new Map();
  for (const [groupId, groupSamples] of groups.entries()) {
    const stratum = primaryStratum(groupSamples);
    const key = `${stratum.bank}|${stratum.form}|${stratum.quality}`;
    if (!byStratum.has(key)) byStratum.set(key, { stratum, groups: [] });
    byStratum.get(key).groups.push({ groupId, digest: sha256Text(`${cfg.seed}|${groupId}|${key}`) });
  }

  const splitOfGroup = new Map();
  const cycle = cfg.ratio.tune + cfg.ratio.test;
  for (const key of [...byStratum.keys()].sort()) {
    const { groups: stratumGroups } = byStratum.get(key);
    stratumGroups.sort((a, b) => (a.digest === b.digest ? compareCodeUnits(a.groupId, b.groupId) : compareCodeUnits(a.digest, b.digest)));
    stratumGroups.forEach((entry, index) => {
      splitOfGroup.set(entry.groupId, index % cycle < cfg.ratio.tune ? 'tune' : 'test');
    });
  }

  const manifestGroups = [...groups.entries()].map(([groupId, groupSamples]) => ({
    id: groupId,
    split: splitOfGroup.get(groupId),
    stratum: primaryStratum(groupSamples),
    sampleIds: groupSamples.map((s) => s.id).sort((a, b) => compareCodeUnits(a, b)),
    sampleCount: groupSamples.length,
    inputSha256s: [...new Set(groupSamples.map((s) => s.inputSha256))].sort(),
  })).sort((a, b) => compareCodeUnits(a.id, b.id));

  const manifestSamples = samples.map((s) => ({
    id: s.id,
    paymentGroup: s.paymentGroup,
    split: splitOfGroup.get(s.paymentGroup),
    input: s.input,
    inputSha256: s.inputSha256,
    inputBytes: s.inputBytes,
    truthDigest: canonicalHash(s.truth),
    strata: { ...s.strata },
  })).sort((a, b) => compareCodeUnits(a.id, b.id));

  const countBy = (items, field, value) => items.filter((item) => item[field] === value).length;
  const counts = {
    groups: {
      tune: countBy(manifestGroups, 'split', 'tune'),
      test: countBy(manifestGroups, 'split', 'test'),
      total: manifestGroups.length,
    },
    samples: {
      tune: countBy(manifestSamples, 'split', 'tune'),
      test: countBy(manifestSamples, 'split', 'test'),
      total: manifestSamples.length,
    },
  };
  if (counts.samples.tune === 0 || counts.samples.test === 0) {
    throw new CliError('SPLIT_EMPTY_SIDE', 'locked split must contain at least one sample in tune and test');
  }

  return {
    schema: SPLIT_SCHEMA,
    manifestVersion: '1',
    datasetId: dataset.datasetId,
    datasetVersion: dataset.datasetVersion,
    synthetic: dataset.synthetic === true,
    lockedDate: dataset.lockedDate ?? null,
    datasetHash,
    labelDigest: digests.labelDigest,
    inputSetDigest: digests.inputSetDigest,
    truthDigest: digests.truthDigest,
    splitConfig: {
      algorithm: cfg.algorithm,
      seed: cfg.seed,
      groupKey: cfg.groupKey,
      strata: [...cfg.strata],
      ratio: { tune: cfg.ratio.tune, test: cfg.ratio.test },
    },
    counts,
    groups: manifestGroups,
    samples: manifestSamples,
  };
}

function sameStringSet(a, b) {
  if (!Array.isArray(a) || !Array.isArray(b) || a.length !== b.length) return false;
  const left = [...a].sort();
  const right = [...b].sort();
  return left.every((value, index) => value === right[index]);
}

export function checkLeakage({ dataset, samples, datasetHash, manifest }) {
  const blockers = [];
  const integrity = [];
  const digests = computeDatasetDigests(samples);
  const sampleById = new Map(samples.map((s) => [s.id, s]));
  const datasetGroups = new Map();
  for (const sample of samples) {
    if (!datasetGroups.has(sample.paymentGroup)) datasetGroups.set(sample.paymentGroup, []);
    datasetGroups.get(sample.paymentGroup).push(sample.id);
  }

  const pushIntegrity = (code, message, extra = {}) => {
    const b = blocker(code, message, extra);
    integrity.push(b);
    blockers.push(b);
  };

  if (!manifest || typeof manifest !== 'object' || Array.isArray(manifest)) {
    pushIntegrity('MANIFEST_INTEGRITY', 'split manifest must be a JSON object');
    return { ok: false, blockers, checks: [], sampleCount: 0, groupCount: 0, counts: null };
  }
  if (manifest.schema !== SPLIT_SCHEMA || manifest.manifestVersion !== '1') {
    pushIntegrity('MANIFEST_INTEGRITY', 'split manifest schema or version is not supported');
  }
  if (manifest.datasetId !== dataset.datasetId || manifest.datasetVersion !== dataset.datasetVersion) {
    pushIntegrity('MANIFEST_INTEGRITY', 'split manifest dataset id/version does not match the dataset');
  }
  if (manifest.datasetHash !== datasetHash || manifest.labelDigest !== digests.labelDigest) {
    pushIntegrity('MANIFEST_INTEGRITY', 'split manifest dataset or label digest does not match the dataset');
  }
  if (manifest.inputSetDigest !== digests.inputSetDigest || manifest.truthDigest !== digests.truthDigest) {
    pushIntegrity('MANIFEST_INTEGRITY', 'split manifest input or truth digest does not match the dataset');
  }

  const mSamples = Array.isArray(manifest.samples) ? manifest.samples : [];
  const mGroups = Array.isArray(manifest.groups) ? manifest.groups : [];
  const mSampleIds = mSamples.map((entry) => entry?.id);
  if (!sameStringSet(mSampleIds, samples.map((s) => s.id))) {
    pushIntegrity('MANIFEST_INTEGRITY', 'split manifest sample set does not match the dataset');
  }
  const mGroupIds = mGroups.map((entry) => entry?.id);
  if (!sameStringSet(mGroupIds, [...datasetGroups.keys()])) {
    pushIntegrity('MANIFEST_INTEGRITY', 'split manifest group set does not match the dataset');
  }

  const groupEntrySplits = new Map();
  for (const entry of mGroups) {
    if (!entry || !isNonEmptyString(entry.id)) {
      pushIntegrity('MANIFEST_INTEGRITY', 'split manifest group entry is malformed');
      continue;
    }
    if (!ALLOWED_SPLITS.has(entry.split)) {
      blockers.push(blocker('SPLIT_VALUE_INVALID', 'split manifest group split must be tune or test', { group: entry.id }));
    }
    if (!Array.isArray(entry.sampleIds) || !sameStringSet(entry.sampleIds, datasetGroups.get(entry.id) ?? [])) {
      pushIntegrity('MANIFEST_INTEGRITY', 'split manifest group sample ids do not match the dataset', { group: entry.id });
    }
    if (!groupEntrySplits.has(entry.id)) groupEntrySplits.set(entry.id, new Set());
    if (ALLOWED_SPLITS.has(entry.split)) groupEntrySplits.get(entry.id).add(entry.split);
  }

  const sampleSplitsById = new Map();
  const groupSplits = new Map();
  const inputHashSplits = new Map();
  const seenManifestSamples = new Set();
  const duplicateSampleIds = new Set();

  for (const entry of mSamples) {
    if (!entry || !isNonEmptyString(entry.id)) {
      pushIntegrity('MANIFEST_INTEGRITY', 'split manifest sample entry is malformed');
      continue;
    }
    if (seenManifestSamples.has(entry.id)) duplicateSampleIds.add(entry.id);
    seenManifestSamples.add(entry.id);
    const source = sampleById.get(entry.id);
    if (!source) {
      pushIntegrity('MANIFEST_INTEGRITY', 'split manifest references an unknown sample', { sample: entry.id });
      continue;
    }
    if (entry.paymentGroup !== source.paymentGroup
        || entry.input !== source.input
        || entry.inputSha256 !== source.inputSha256
        || entry.truthDigest !== canonicalHash(source.truth)) {
      pushIntegrity('MANIFEST_INTEGRITY', 'split manifest sample metadata does not match the dataset', { sample: entry.id });
    }
    if (!ALLOWED_SPLITS.has(entry.split)) {
      blockers.push(blocker('SPLIT_VALUE_INVALID', 'split manifest sample split must be tune or test', { sample: entry.id }));
      continue;
    }
    if (!sampleSplitsById.has(entry.id)) sampleSplitsById.set(entry.id, new Set());
    sampleSplitsById.get(entry.id).add(entry.split);
    if (!groupSplits.has(entry.paymentGroup)) groupSplits.set(entry.paymentGroup, new Set());
    groupSplits.get(entry.paymentGroup).add(entry.split);
    if (!inputHashSplits.has(entry.inputSha256)) inputHashSplits.set(entry.inputSha256, new Set());
    inputHashSplits.get(entry.inputSha256).add(entry.split);
  }

  for (const [groupId, splits] of groupEntrySplits.entries()) {
    if (!groupSplits.has(groupId)) groupSplits.set(groupId, new Set());
    for (const split of splits) groupSplits.get(groupId).add(split);
  }

  for (const [groupId, splits] of [...groupSplits.entries()].sort(([a], [b]) => compareCodeUnits(a, b))) {
    if (splits.has('tune') && splits.has('test')) {
      blockers.push(blocker(
        'LEAK_PAYMENT_GROUP_OVERLAP',
        'payment group appears in both tune and test splits',
        { group: groupId },
      ));
    }
  }
  for (const [sampleId, splits] of [...sampleSplitsById.entries()].sort(([a], [b]) => compareCodeUnits(a, b))) {
    if (splits.size > 1) {
      blockers.push(blocker('LEAK_SAMPLE_OVERLAP', 'sample appears in more than one split', { sample: sampleId }));
    }
  }
  for (const sampleId of [...duplicateSampleIds].sort()) {
    blockers.push(blocker('LEAK_SAMPLE_OVERLAP', 'sample id is duplicated in the split manifest', { sample: sampleId }));
  }
  for (const [hash, splits] of inputHashSplits.entries()) {
    if (splits.has('tune') && splits.has('test')) {
      blockers.push(blocker('LEAK_INPUT_HASH_OVERLAP', 'identical input bytes appear in both tune and test splits'));
    }
  }

  if (manifest.counts) {
    const actualSamples = { tune: 0, test: 0, total: mSamples.length };
    for (const entry of mSamples) {
      if (ALLOWED_SPLITS.has(entry?.split)) actualSamples[entry.split] += 1;
    }
    const expected = manifest.counts.samples;
    if (!expected || expected.tune !== actualSamples.tune || expected.test !== actualSamples.test
        || expected.total !== actualSamples.total) {
      pushIntegrity('MANIFEST_INTEGRITY', 'split manifest sample counts do not match its assignments');
    }
    const actualGroups = { tune: 0, test: 0, total: mGroups.length };
    for (const entry of mGroups) {
      if (ALLOWED_SPLITS.has(entry?.split)) actualGroups[entry.split] += 1;
    }
    const expectedGroups = manifest.counts.groups;
    if (!expectedGroups || expectedGroups.tune !== actualGroups.tune || expectedGroups.test !== actualGroups.test
        || expectedGroups.total !== actualGroups.total) {
      pushIntegrity('MANIFEST_INTEGRITY', 'split manifest group counts do not match its assignments');
    }
  } else {
    pushIntegrity('MANIFEST_INTEGRITY', 'split manifest counts are required');
  }

  const has = (code) => blockers.some((b) => b.code === code);
  const checks = [
    { name: 'manifest-identity-and-dataset-digests', ok: integrity.length === 0 },
    { name: 'payment-group-single-split', ok: !has('LEAK_PAYMENT_GROUP_OVERLAP') },
    { name: 'sample-single-split', ok: !has('LEAK_SAMPLE_OVERLAP') },
    { name: 'input-hash-single-split', ok: !has('LEAK_INPUT_HASH_OVERLAP') },
    { name: 'split-values-tune-test-only', ok: !has('SPLIT_VALUE_INVALID') },
  ];

  return {
    ok: blockers.length === 0,
    blockers,
    checks,
    sampleCount: mSamples.length,
    groupCount: mGroups.length,
    counts: manifest.counts ?? null,
  };
}

export function selectSplitSamples(manifest, splitName) {
  if (!ALLOWED_SPLITS.has(splitName)) {
    throw new CliError('INVALID_SPLIT', 'split must be tune or test', { exitCode: 1 });
  }
  const selected = (manifest.samples || [])
    .filter((entry) => entry.split === splitName)
    .sort((a, b) => compareCodeUnits(a.id, b.id));
  if (selected.length === 0) {
    throw new CliError('SPLIT_EMPTY', `locked split ${splitName} has no samples`);
  }
  const groups = new Set(selected.map((entry) => entry.paymentGroup));
  return { splitName, samples: selected, groupCount: groups.size };
}

export function verifySelectedInputs(manifestSelected, datasetSamples, datasetDir) {
  const datasetById = new Map(datasetSamples.map((s) => [s.id, s]));
  const bytesById = new Map();
  const truthById = new Map();
  let bytesVerified = 0;
  const records = [];
  for (const entry of manifestSelected) {
    const source = datasetById.get(entry.id);
    if (!source || source.paymentGroup !== entry.paymentGroup || source.input !== entry.input
        || source.inputSha256 !== entry.inputSha256 || canonicalHash(source.truth) !== entry.truthDigest) {
      throw new CliError('INPUT_TRUTH_MISMATCH', `locked manifest entry does not match dataset for sample ${entry.id}`);
    }
    const file = path.resolve(datasetDir, entry.input);
    const rel = path.relative(path.resolve(datasetDir), file);
    if (rel.startsWith('..') || path.isAbsolute(rel)) {
      throw new CliError('DATASET_INPUT_PATH_INVALID', `sample ${entry.id} input escapes the dataset directory`);
    }
    let bytes;
    try {
      bytes = fs.readFileSync(file);
    } catch {
      throw new CliError('DATASET_INPUT_MISSING', `sample ${entry.id} input file is missing`);
    }
    const actual = sha256Bytes(bytes);
    if (actual !== entry.inputSha256) {
      throw new CliError('INPUT_BYTES_CHANGED', `sample ${entry.id} input bytes changed after locking`);
    }
    bytesVerified += bytes.length;
    bytesById.set(entry.id, bytes);
    truthById.set(entry.id, source.truth);
    records.push({ id: entry.id, inputSha256: entry.inputSha256 });
  }
  const truthRecords = [...truthById.entries()]
    .sort(([a], [b]) => compareCodeUnits(a, b))
    .map(([id, truth]) => ({ id, truth }));
  return {
    verifiedCount: records.length,
    bytesVerified,
    selectedInputDigest: canonicalHash(records),
    selectedTruthDigest: canonicalHash(truthRecords),
    bytesById,
    truthById,
  };
}