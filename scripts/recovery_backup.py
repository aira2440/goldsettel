#!/usr/bin/env python3
"""Cold, encrypted backup and restore for an isolated GoldSettle PostgreSQL deployment."""
import argparse
from contextlib import contextmanager
import datetime as dt
import fcntl
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
import tarfile
import tempfile
import time
import uuid


class RecoveryError(Exception):
    pass


def command(*args, capture=False, clean_source=False):
    env = os.environ.copy()
    if clean_source:
        env["PGOPTIONS"] = "-c default_transaction_read_only=on"
    return subprocess.run(
        args, check=True, stderr=subprocess.DEVNULL,
        stdout=subprocess.PIPE if capture else subprocess.DEVNULL, env=env, text=True,
    ).stdout


def query(sql, source=False):
    return command("psql", "-XAtw", "-v", "ON_ERROR_STOP=1", "-c", sql, capture=True, clean_source=source).strip()


@contextmanager
def database_lease():
    # Match the runtime writer's advisory lock and hold the session across pg_dump.
    env = os.environ | {"PGOPTIONS": "-c default_transaction_read_only=on", "PGCONNECT_TIMEOUT": "5"}
    with subprocess.Popen(("psql", "-XAtqw", "-v", "ON_ERROR_STOP=1"), stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                          stderr=subprocess.DEVNULL, env=env, text=True) as session:
        try:
            session.stdin.write("SELECT pg_try_advisory_lock(505005);\n")
            session.stdin.flush()
            if session.stdout.readline().strip() != "t":
                raise RecoveryError("PostgreSQL may have an active writer or be unavailable.")
            yield
        finally:
            session.terminate()


def checksum(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def backup(data, archive, certificate, work):
    data = data.resolve(strict=True)
    if work.is_relative_to(data) or archive.resolve().is_relative_to(data):
        raise RecoveryError("Keep the backup and scratch directories outside service data.")
    if (not (data / "store.postgres").is_file() or (data / "store.rollback.pending").exists() or
            archive.exists() or archive.is_symlink()):
        raise RecoveryError("An active PostgreSQL data directory and a new archive path are required.")
    fd = os.open(data / "store.writer", os.O_CREAT | os.O_RDWR | os.O_NOFOLLOW, 0o600)
    with os.fdopen(fd, "wb") as lease:
        try:
            fcntl.flock(lease, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise RecoveryError("The service still owns the data directory. Stop it before backup.") from None
        with database_lease():
            activation = query('SELECT "ActivationId" FROM goldsettle."Checkpoints" WHERE "Stage" = \'active\'', source=True)
            if not re.fullmatch(r"[a-fA-F0-9]{32}", activation) or activation != (data / "store.postgres").read_text():
                raise RecoveryError("PostgreSQL and the data directory are not an active matched pair.")
            database = query("SELECT current_database()", source=True)
            started = dt.datetime.now(dt.timezone.utc)
            command("pg_dump", "--no-password", "--format=custom", "--file", str(work / "db.dump"), clean_source=True)
            (work / "manifest.json").write_text(json.dumps({
                "version": 1, "captured_utc": started.isoformat(), "source_db": database,
            }), encoding="utf-8")
            with tarfile.open(work / "payload.tar", "w") as tar:
                for name in ("db.dump", "manifest.json"):
                    tar.add(work / name, arcname=name)
                for path in sorted(data.rglob("*")):
                    relative = path.relative_to(data)
                    if relative.name.endswith(".writer") or relative.name == "store.recovery":
                        continue
                    mode = path.lstat().st_mode
                    if not stat.S_ISDIR(mode) and not stat.S_ISREG(mode):
                        raise RecoveryError("The data directory contains an unsupported file.")
                    tar.add(path, arcname="data/" + relative.as_posix(), recursive=False)
            command("openssl", "cms", "-encrypt", "-binary", "-aes-256-gcm", "-outform", "DER",
                    "-in", str(work / "payload.tar"), "-out", str(work / "encrypted"), str(certificate))
            # Publish only a complete encrypted archive. Temporary plaintext stays in the private work area.
            archive.parent.resolve(strict=True)
            with tempfile.NamedTemporaryFile(dir=archive.parent, delete=False) as target:
                try:
                    with (work / "encrypted").open("rb") as source:
                        shutil.copyfileobj(source, target)
                    target.flush()
                    os.fsync(target.fileno())
                    os.link(target.name, archive)
                finally:
                    Path(target.name).unlink(missing_ok=True)
            print(f"captured_utc={started.isoformat()} sha256={checksum(archive)}")


def restore(data, archive, certificate, key, fingerprint, work):
    started = time.monotonic()
    frozen_archive = work / "encrypted"
    shutil.copyfile(archive, frozen_archive)
    if not re.fullmatch(r"[a-fA-F0-9]{64}", fingerprint) or checksum(frozen_archive) != fingerprint.lower():
        raise RecoveryError("Archive differs from the trusted encrypted backup digest.")
    if data.exists() or data.is_symlink():
        raise RecoveryError("Restore requires a new data directory.")
    db = query("SELECT current_database()")
    command("openssl", "cms", "-decrypt", "-binary", "-inform", "DER", "-in", str(frozen_archive),
            "-recip", str(certificate), "-inkey", str(key), "-out", str(work / "payload.tar"))
    with tarfile.open(work / "payload.tar", "r") as tar:
        seen = set()
        for item in tar.getmembers():
            path = Path(item.name)
            if (item.name in seen or path.is_absolute() or ".." in path.parts or
                    not (item.isfile() or item.isdir()) or
                    not (item.name in {"db.dump", "manifest.json"} or path.parts and path.parts[0] == "data")):
                raise RecoveryError("The archive contains an unsupported entry.")
            seen.add(item.name)
            # Ignore archived ownership and apply least privilege to all recovered files.
            tar.extract(item, work, filter="data")
    manifest = json.loads((work / "manifest.json").read_text(encoding="utf-8"))
    recovered = work / "data"
    if (manifest["version"] != 1 or manifest["source_db"] == db or not (recovered / "store.postgres").is_file()):
        raise RecoveryError("Restore requires a separate target database and a valid PostgreSQL archive.")
    captured = dt.datetime.fromisoformat(manifest["captured_utc"])
    age = int((dt.datetime.now(dt.timezone.utc) - captured).total_seconds())
    if age < 0:
        raise RecoveryError("Backup timestamp is later than the restore clock.")
    if query("""SELECT count(*) FROM pg_namespace
                WHERE nspname NOT LIKE 'pg_%' AND nspname NOT IN ('information_schema', 'public')""") != "0" or query(
        "SELECT count(*) FROM pg_class WHERE relnamespace = 'public'::regnamespace"
    ) != "0":
        raise RecoveryError("Restore requires an empty target database.")

    data.mkdir(mode=0o700)
    # A failed restore leaves the target fenced. Never reuse that target for a retry.
    marker = str(uuid.uuid4())
    (data / "store.recovery").write_text(marker + "\n", encoding="utf-8")
    (data / "store.rollback.pending").touch(exist_ok=False)
    command("pg_restore", "--no-password", "--no-owner", "--no-acl", "--single-transaction",
            "--exit-on-error", "--dbname", db, str(work / "db.dump"))
    # Rename is not required across filesystems. The pending marker prevents startup until copies finish.
    for path in sorted(recovered.rglob("*")):
        relative = path.relative_to(recovered)
        if relative.name in {"store.recovery", "store.rollback.pending"} or relative.name.endswith(".writer"):
            continue
        target = data / relative
        if path.is_dir():
            target.mkdir(mode=0o700)
        else:
            with path.open("rb") as source, target.open("xb") as output:
                shutil.copyfileobj(source, output)
                output.flush()
                os.fsync(output.fileno())
    # Flush copied state and both markers before removing the startup fence.
    for directory in [p for p in data.rglob("*") if p.is_dir()] + [data, data.parent]:
        fd = os.open(directory, os.O_RDONLY | os.O_DIRECTORY)
        try:
            os.fsync(fd)
        finally:
            os.close(fd)
    (data / "store.rollback.pending").unlink()
    fd = os.open(data, os.O_RDONLY | os.O_DIRECTORY)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)
    print(f"recovery_id={marker} restore_seconds={time.monotonic() - started:.3f} backup_age_seconds={age}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--scratch", type=Path, required=True, help="Private encrypted filesystem or tmpfs")
    sub = parser.add_subparsers(dest="action", required=True)
    for name in ("backup", "restore"):
        operation = sub.add_parser(name)
        operation.add_argument("data", type=Path)
        operation.add_argument("archive", type=Path)
        operation.add_argument("certificate", type=Path)
        if name == "restore":
            operation.add_argument("key", type=Path)
            operation.add_argument("trusted_sha256")
    args = parser.parse_args()
    os.umask(0o077)
    if not os.environ.get("PGSERVICE") or os.environ.get("PGDATABASE"):
        parser.exit(1, "Select a dedicated PostgreSQL service using PGSERVICE and unset PGDATABASE.\n")
    try:
        with tempfile.TemporaryDirectory(dir=args.scratch, prefix="goldsettle-") as directory:
            work = Path(directory)
            if args.action == "backup":
                backup(args.data, args.archive, args.certificate, work)
            else:
                restore(args.data, args.archive, args.certificate, args.key, args.trusted_sha256, work)
    except RecoveryError as error:
        parser.exit(1, str(error) + "\n")
    except (OSError, ValueError, KeyError, TypeError, tarfile.TarError, subprocess.SubprocessError) as error:
        tool = f" in {Path(error.cmd[0]).name}" if isinstance(error, subprocess.CalledProcessError) else ""
        parser.exit(1, f"Recovery operation failed ({type(error).__name__}{tool}). Inspect isolated resources before retry.\n")


if __name__ == "__main__":
    main()
