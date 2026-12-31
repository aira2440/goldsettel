using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace GoldSettle.Ocr.ContractTests;

[Trait("Category", "Contract")]
public sealed class ContractWorkflowTests
{
    private static string RepoRoot { get; } = FindRepoRoot();
    private static string ContractsDir => Path.Combine(RepoRoot, "ocr-service", "contracts");
    private static string OpenApiPath => Path.Combine(ContractsDir, "openapi.v1.json");
    private static string ReadingSchemaPath => Path.Combine(ContractsDir, "receipt-reading-v2.schema.json");

    [Fact]
    public void SyntheticFullContractAndSchemaWorkflow()
    {
        using var validator = new JsonSchemaSubsetValidator();
        using var openApi = JsonDocument.Parse(File.ReadAllText(OpenApiPath));
        using var readingSchema = JsonDocument.Parse(File.ReadAllText(ReadingSchemaPath));
        var openApiRoot = openApi.RootElement;
        var readingSchemaRoot = readingSchema.RootElement;

        Assert.Equal("3.1.0", openApiRoot.GetProperty("openapi").GetString());
        Assert.Equal("https://json-schema.org/draft/2020-12/schema", openApiRoot.GetProperty("jsonSchemaDialect").GetString());
        Assert.StartsWith("1.", openApiRoot.GetProperty("info").GetProperty("version").GetString());
        var info = openApiRoot.GetProperty("info");
        AssertTextContains(info.GetProperty("description").GetString()!, "bank-agnostic", StringComparison.OrdinalIgnoreCase);
        AssertTextContains(info.GetProperty("description").GetString()!, "no bank-specific", StringComparison.OrdinalIgnoreCase);

        var paths = openApiRoot.GetProperty("paths");
        var pathNames = paths.EnumerateObject().Select(path => path.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[]
        {
            "/health/live", "/health/ready", "/metrics", "/v1/jobs", "/v1/jobs/{jobId}",
            "/v1/readings", "/v1/readings/{readingId}"
        }, pathNames);

        foreach (var path in paths.EnumerateObject())
        {
            foreach (var operation in path.Value.EnumerateObject())
            {
                Assert.NotEqual("delete", operation.Name);
                Assert.NotEqual("put", operation.Name);
                Assert.NotEqual("patch", operation.Name);
            }
        }
        Assert.False(paths.GetProperty("/v1/readings/{readingId}").TryGetProperty("delete", out _));

        var live = GetOperation(openApiRoot, "/health/live", "get");
        var ready = GetOperation(openApiRoot, "/health/ready", "get");
        AssertNoRequiredSecurity(live);
        AssertNoRequiredSecurity(ready);
        var metrics = GetOperation(openApiRoot, "/metrics", "get");
        Assert.False(metrics.TryGetProperty("security", out var metricsSecurity) && metricsSecurity.GetArrayLength() == 0);

        var bearer = openApiRoot.GetProperty("components").GetProperty("securitySchemes").GetProperty("serviceBearer");
        Assert.Equal("http", bearer.GetProperty("type").GetString());
        Assert.Equal("bearer", bearer.GetProperty("scheme").GetString());
        Assert.Equal("64-hex", bearer.GetProperty("bearerFormat").GetString());
        var bearerDescription = bearer.GetProperty("description").GetString()!;
        AssertTextContains(bearerDescription, "SHA-256", StringComparison.OrdinalIgnoreCase);
        AssertTextContains(bearerDescription, "goldsettle-engine", StringComparison.OrdinalIgnoreCase);
        AssertTextContains(bearerDescription, "401");
        AssertTextContains(bearerDescription, "403");
        Assert.True(openApiRoot.TryGetProperty("security", out var globalSecurity));
        Assert.Contains(globalSecurity.EnumerateArray(), item => item.TryGetProperty("serviceBearer", out _));

        var createJob = GetOperation(openApiRoot, "/v1/jobs", "post");
        var idempotencyHeader = createJob.GetProperty("parameters").EnumerateArray()
            .Select(parameter => Deref(openApiRoot, parameter))
            .Single(parameter => parameter.GetProperty("name").GetString() == "Idempotency-Key");
        Assert.Equal("header", idempotencyHeader.GetProperty("in").GetString());
        Assert.Equal(200, idempotencyHeader.GetProperty("schema").GetProperty("maxLength").GetInt32());
        var requestSchema = createJob.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema");
        var createJobRequestSchema = Deref(openApiRoot, requestSchema);
        var createJobRequestProperties = createJobRequestSchema.GetProperty("properties");
        Assert.True(createJobRequestProperties.TryGetProperty("idempotencyKey", out _));
        Assert.False(createJobRequestProperties.TryGetProperty("readerVersion", out _));
        Assert.True(createJobRequestProperties.GetProperty("callbackUrl").TryGetProperty("const", out var callbackConst)
            && callbackConst.ValueKind == JsonValueKind.Null);
        Assert.True(createJobRequestSchema.GetProperty("description").GetString()!.Contains("readerVersion", StringComparison.Ordinal));
        var jobSchema = Deref(openApiRoot, openApiRoot.GetProperty("components").GetProperty("schemas").GetProperty("Job"));
        Assert.True(jobSchema.GetProperty("properties").TryGetProperty("readerVersion", out _));
        var createResponses = createJob.GetProperty("responses");
        foreach (var status in new[] { "200", "202", "400", "401", "403", "409", "413", "429", "500", "503" })
            Assert.True(createResponses.TryGetProperty(status, out _), $"Missing {status} response for POST /v1/jobs.");
        foreach (var status in new[] { "400", "401", "403", "409", "413", "429", "500", "503" })
            AssertProblemResponse(openApiRoot, "/v1/jobs", "post", status);
        foreach (var status in new[] { "400", "401", "403", "404", "500", "503" })
            AssertProblemResponse(openApiRoot, "/v1/jobs/{jobId}", "get", status);
        foreach (var status in new[] { "400", "401", "403", "404", "500", "503" })
            AssertProblemResponse(openApiRoot, "/v1/readings/{readingId}", "get", status);
        foreach (var status in new[] { "400", "401", "403", "500", "503" })
            AssertProblemResponse(openApiRoot, "/v1/readings", "get", status);
        AssertProblemResponse(openApiRoot, "/health/live", "get", "500");
        AssertProblemResponse(openApiRoot, "/health/ready", "get", "503");
        AssertProblemResponse(openApiRoot, "/health/ready", "get", "500");
        AssertProblemResponse(openApiRoot, "/metrics", "get", "401");
        AssertProblemResponse(openApiRoot, "/metrics", "get", "403");
        AssertProblemResponse(openApiRoot, "/metrics", "get", "503");
        AssertProblemResponse(openApiRoot, "/metrics", "get", "500");

        var exampleRefs = new List<string>();
        CollectExampleRefs(openApiRoot, exampleRefs);
        var referencedExamples = exampleRefs.Distinct().OrderBy(name => Path.GetFileName(name), StringComparer.Ordinal).ToArray();
        var diskExamples = Directory.GetFiles(Path.Combine(ContractsDir, "examples"), "*.json")
            .Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        Assert.Equal(diskExamples, referencedExamples.Select(Path.GetFileName).ToArray());
        foreach (var reference in referencedExamples)
            Assert.True(File.Exists(Path.Combine(ContractsDir, reference)), $"Missing referenced example '{reference}'.");

        using var createRequest = LoadExample("create-job.request.json");
        using var create202 = LoadExample("create-job.response.202.json");
        using var create200 = LoadExample("create-job.response.200.json");
        using var getJob = LoadExample("get-job.response.json");
        using var listReadings = LoadExample("list-readings.response.json");
        using var readingReview = LoadExample("receipt-reading-v2.review.json");
        using var readingUnavailable = LoadExample("receipt-reading-v2.unavailable.json");
        using var error400 = LoadExample("error.400.validation.json");
        using var error401 = LoadExample("error.401.unauthorized.json");
        using var error403 = LoadExample("error.403.forbidden.json");
        using var error409 = LoadExample("error.409.idempotency-conflict.json");
        using var error429 = LoadExample("error.429.backpressure.json");
        using var error503 = LoadExample("error.503.unavailable.json");

        AssertValid(validator, createRequest.RootElement, requestSchema, openApiRoot, OpenApiPath, "create-job.request");
        AssertValid(validator, create202.RootElement, GetResponseSchema(openApiRoot, "/v1/jobs", "post", "202"), openApiRoot, OpenApiPath, "create-job.response.202");
        AssertValid(validator, create200.RootElement, GetResponseSchema(openApiRoot, "/v1/jobs", "post", "200"), openApiRoot, OpenApiPath, "create-job.response.200");
        AssertValid(validator, getJob.RootElement, GetResponseSchema(openApiRoot, "/v1/jobs/{jobId}", "get", "200"), openApiRoot, OpenApiPath, "get-job.response");
        AssertValid(validator, listReadings.RootElement, GetResponseSchema(openApiRoot, "/v1/readings", "get", "200"), openApiRoot, OpenApiPath, "list-readings.response");
        AssertValid(validator, readingReview.RootElement, GetResponseSchema(openApiRoot, "/v1/readings/{readingId}", "get", "200"), openApiRoot, OpenApiPath, "receipt-reading-v2.review via OpenAPI");
        AssertValid(validator, readingUnavailable.RootElement, GetResponseSchema(openApiRoot, "/v1/readings/{readingId}", "get", "200"), openApiRoot, OpenApiPath, "receipt-reading-v2.unavailable via OpenAPI");
        AssertValid(validator, readingReview.RootElement, readingSchemaRoot, readingSchemaRoot, ReadingSchemaPath, "receipt-reading-v2.review standalone schema");
        AssertValid(validator, readingUnavailable.RootElement, readingSchemaRoot, readingSchemaRoot, ReadingSchemaPath, "receipt-reading-v2.unavailable standalone schema");
        AssertProblemExample(validator, openApiRoot, error400, 400, "validation-failed", "error.400");
        AssertProblemExample(validator, openApiRoot, error401, 401, "unauthorized", "error.401");
        AssertProblemExample(validator, openApiRoot, error403, 403, "forbidden", "error.403");
        AssertProblemExample(validator, openApiRoot, error409, 409, "idempotency-conflict", "error.409");
        AssertProblemExample(validator, openApiRoot, error429, 429, "backpressure", "error.429");
        AssertProblemExample(validator, openApiRoot, error503, 503, "service-unavailable", "error.503");

        // Synthetic end-to-end contract workflow: request -> accepted/duplicate job -> job state -> reading -> list.
        var request = createRequest.RootElement;
        var created202 = create202.RootElement;
        var duplicate200 = create200.RootElement;
        Assert.Equal(9001, request.GetProperty("attachmentId").GetInt32());
        var idempotencyKey = request.GetProperty("idempotencyKey").GetString()!;
        Assert.Equal("job:9001", created202.GetProperty("jobId").GetString());
        Assert.Equal(created202.GetProperty("jobId").GetString(), duplicate200.GetProperty("jobId").GetString());
        Assert.Equal(idempotencyKey, created202.GetProperty("idempotencyKey").GetString());
        Assert.Equal(idempotencyKey, duplicate200.GetProperty("idempotencyKey").GetString());
        Assert.Equal("queued", created202.GetProperty("state").GetString());
        Assert.Equal("queued", duplicate200.GetProperty("state").GetString());

        var job = getJob.RootElement;
        Assert.Equal(created202.GetProperty("jobId").GetString(), job.GetProperty("jobId").GetString());
        Assert.Equal(request.GetProperty("attachmentId").GetInt32(), job.GetProperty("attachmentId").GetInt32());
        Assert.Equal(request.GetProperty("originalDigest").GetString(), job.GetProperty("originalDigest").GetString());
        Assert.Equal(request.GetProperty("sourceRevision").GetInt32(), job.GetProperty("sourceRevision").GetInt32());
        Assert.Equal(request.GetProperty("configVersion").GetString(), job.GetProperty("configVersion").GetString());
        Assert.True(job.GetProperty("attempts").GetInt32() >= 0);

        var reading = readingReview.RootElement;
        Assert.Equal(job.GetProperty("jobId").GetString(), reading.GetProperty("jobId").GetString());
        Assert.Equal(request.GetProperty("attachmentId").GetInt32(), reading.GetProperty("attachmentId").GetInt32());
        Assert.Equal(request.GetProperty("originalDigest").GetString(), reading.GetProperty("originalDigest").GetString());
        Assert.Equal(request.GetProperty("sourceRevision").GetInt32(), reading.GetProperty("sourceRevision").GetInt32());
        Assert.Equal(request.GetProperty("configVersion").GetString(), reading.GetProperty("configVersion").GetString());
        Assert.Equal(job.GetProperty("readerVersion").GetString(), reading.GetProperty("readerVersion").GetString());
        Assert.StartsWith("rr:9001:v", reading.GetProperty("readingId").GetString());

        var unavailable = readingUnavailable.RootElement;
        Assert.Equal(reading.GetProperty("jobId").GetString(), unavailable.GetProperty("jobId").GetString());
        Assert.Equal(reading.GetProperty("attachmentId").GetInt32(), unavailable.GetProperty("attachmentId").GetInt32());
        Assert.Equal(reading.GetProperty("originalDigest").GetString(), unavailable.GetProperty("originalDigest").GetString());
        Assert.Equal("unavailable", unavailable.GetProperty("outcome").GetString());
        Assert.Equal("tool-missing", unavailable.GetProperty("failureClass").GetString());
        Assert.Equal(0, unavailable.GetProperty("pages").GetArrayLength());
        Assert.NotEqual(0, unavailable.GetProperty("unavailable").GetArrayLength());

        var summary = listReadings.RootElement.GetProperty("readings").EnumerateArray()
            .Single(item => item.GetProperty("readingId").GetString() == reading.GetProperty("readingId").GetString());
        Assert.Equal(reading.GetProperty("jobId").GetString(), summary.GetProperty("jobId").GetString());
        Assert.Equal(reading.GetProperty("outcome").GetString(), summary.GetProperty("outcome").GetString());
        Assert.Equal(reading.GetProperty("readingVersion").GetInt32(), summary.GetProperty("readingVersion").GetInt32());
        Assert.Equal(reading.GetProperty("schemaVersion").GetInt32(), summary.GetProperty("schemaVersion").GetInt32());
        Assert.False(summary.GetProperty("autoApprovalEligible").GetBoolean());

        AssertReadingSafety(readingReview.RootElement, "review");
        AssertReadingSafety(readingUnavailable.RootElement, "unavailable");

        var reviewSlips = readingReview.RootElement.GetProperty("pages")[0].GetProperty("slips");
        var firstSlip = reviewSlips[0];
        Assert.Equal("conflict", firstSlip.GetProperty("fields").GetProperty("tracking").GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, firstSlip.GetProperty("fields").GetProperty("tracking").GetProperty("value").ValueKind);
        Assert.Equal("unknown", firstSlip.GetProperty("fields").GetProperty("depositor").GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, firstSlip.GetProperty("fields").GetProperty("depositor").GetProperty("value").ValueKind);
        Assert.True(readingReview.RootElement.GetProperty("reviewRequired").GetBoolean());
        Assert.False(readingReview.RootElement.GetProperty("autoApprovalEligible").GetBoolean());

        // Negative fail-closed checks: invalid documents must be rejected by the frozen schema.
        using (var conflictWithValue = Mutate("receipt-reading-v2.review.json", root =>
               {
                   var slips = root.AsObject()["pages"]!.AsArray()[0]!.AsObject()["slips"]!.AsArray();
                   var tracking = slips[0]!.AsObject()["fields"]!.AsObject()["tracking"]!.AsObject();
                   tracking["value"] = "00123456";
               }))
        {
            Assert.NotEmpty(validator.Validate(conflictWithValue.RootElement, readingSchemaRoot, readingSchemaRoot, ReadingSchemaPath));
        }
        using (var wrongVersion = Mutate("receipt-reading-v2.review.json", root => root["schemaVersion"] = 3))
            Assert.NotEmpty(validator.Validate(wrongVersion.RootElement, readingSchemaRoot, readingSchemaRoot, ReadingSchemaPath));
        using (var missingRequired = Mutate("receipt-reading-v2.review.json", root => root.Remove("reviewRequired")))
            Assert.NotEmpty(validator.Validate(missingRequired.RootElement, readingSchemaRoot, readingSchemaRoot, ReadingSchemaPath));
        using (var invalidOutcome = Mutate("receipt-reading-v2.review.json", root => root["outcome"] = "auto-approved"))
            Assert.NotEmpty(validator.Validate(invalidOutcome.RootElement, readingSchemaRoot, readingSchemaRoot, ReadingSchemaPath));
        using (var invalidFailureClass = Mutate("receipt-reading-v2.unavailable.json", root => root["failureClass"] = "bank-specific"))
            Assert.NotEmpty(validator.Validate(invalidFailureClass.RootElement, readingSchemaRoot, readingSchemaRoot, ReadingSchemaPath));
        using (var invalidDigest = Mutate("create-job.request.json", root => root["originalDigest"] = "md5:not-a-sha256"))
            Assert.NotEmpty(validator.Validate(invalidDigest.RootElement, createJobRequestSchema, openApiRoot, OpenApiPath));
        using (var nonNullCallback = Mutate("create-job.request.json", root => root["callbackUrl"] = "https://example.invalid/callback"))
            Assert.NotEmpty(validator.Validate(nonNullCallback.RootElement, createJobRequestSchema, openApiRoot, OpenApiPath));
        using (var amountMissingUnit = Mutate("receipt-reading-v2.review.json", root =>
               {
                   var slips = root.AsObject()["pages"]!.AsArray()[0]!.AsObject()["slips"]!.AsArray();
                   slips[0]!.AsObject()["fields"]!.AsObject()["amount"]!.AsObject().Remove("unit");
               }))
            Assert.NotEmpty(validator.Validate(amountMissingUnit.RootElement, readingSchemaRoot, readingSchemaRoot, ReadingSchemaPath));
        using (var amountNonInteger = Mutate("receipt-reading-v2.review.json", root =>
               {
                   var slips = root.AsObject()["pages"]!.AsArray()[0]!.AsObject()["slips"]!.AsArray();
                   slips[0]!.AsObject()["fields"]!.AsObject()["amount"]!.AsObject()["value"] = "800,000,000";
               }))
            Assert.NotEmpty(validator.Validate(amountNonInteger.RootElement, readingSchemaRoot, readingSchemaRoot, ReadingSchemaPath));
        using (var feeMissingUnit = Mutate("receipt-reading-v2.review.json", root =>
               {
                   var slips = root.AsObject()["pages"]!.AsArray()[0]!.AsObject()["slips"]!.AsArray();
                   slips[0]!.AsObject()["fields"]!.AsObject()["fee"]!.AsObject()["unit"] = null;
               }))
            Assert.NotEmpty(validator.Validate(feeMissingUnit.RootElement, readingSchemaRoot, readingSchemaRoot, ReadingSchemaPath));
        using (var invalidProblemStatus = Mutate("error.401.unauthorized.json", root => root["status"] = 200))
            Assert.NotEmpty(validator.Validate(invalidProblemStatus.RootElement,
                openApiRoot.GetProperty("components").GetProperty("schemas").GetProperty("Problem"), openApiRoot, OpenApiPath));

        // Contract documentation must freeze versioning/auth/idempotency/error/safety semantics.
        var contractDocPath = Path.Combine(RepoRoot, "docs", "review", "ocr-service-contract.md");
        Assert.True(File.Exists(contractDocPath), "Missing docs/review/ocr-service-contract.md.");
        var contractDoc = File.ReadAllText(contractDocPath);
        foreach (var token in new[]
                 {
                     "/v1/jobs", "Idempotency-Key", "202", "200", "409", "application/problem+json", "SHA-256", "64-hex",
                     "401", "403", "429", "validation-failed", "idempotency-conflict", "backpressure", "service-unavailable",
                     "tool-missing", "tool-timeout", "tool-crash", "decode-failed", "limits-exceeded", "model-unavailable",
                     "model-timeout", "internal", "reviewRequired", "autoApprovalEligible", "aggregation", "30-day",
                     "3,000", "zero false auto-approval", "feature flag OFF", "18:00", "bank-specific", "SYNTHETIC_BANK_A"
                 })
        {
            Assert.True(contractDoc.Contains(token, StringComparison.Ordinal),
                $"Contract document is missing required token '{token}'.");
        }
        AssertNoPrivateOrSecretContent(contractDoc, contractDocPath);

        var forbiddenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "trackingRule", "trackingRules", "trackingPattern", "trackingRegex", "bankRules", "bankSpecificRules",
            "defaultThreshold", "autoApprove", "autoApproved", "providerEndpoint", "apiKey", "secret"
        };
        foreach (var file in Directory.EnumerateFiles(ContractsDir, "*.json", SearchOption.AllDirectories))
        {
            var raw = File.ReadAllText(file);
            AssertNoPrivateOrSecretContent(raw, file);
            using var document = JsonDocument.Parse(raw);
            AssertNoForbiddenKeys(document.RootElement, forbiddenKeys, file);
        }
    }

    [Fact]
    public void SkeletonOwnershipAndSafetyContract()
    {
        var ocrServiceDir = Path.Combine(RepoRoot, "ocr-service");
        var srcDir = Path.Combine(ocrServiceDir, "src");
        var solutionPath = Path.Combine(ocrServiceDir, "GoldSettle.Ocr.sln");
        Assert.True(File.Exists(solutionPath), "Missing ocr-service/GoldSettle.Ocr.sln.");
        var solution = File.ReadAllText(solutionPath);

        Assert.False(File.Exists(Path.Combine(ocrServiceDir, "GoldSettle.Ocr.csproj")));
        Assert.Empty(Directory.GetFiles(ocrServiceDir, "*.csproj", SearchOption.TopDirectoryOnly));
        Assert.Empty(Directory.GetFiles(srcDir, "*.csproj", SearchOption.TopDirectoryOnly));

        var requiredAreas = new[] { "Host", "Auth", "Jobs", "Segmentation", "Extraction", "Parsing", "Confidence", "Retention", "Observability" };
        foreach (var area in requiredAreas)
        {
            var areaDirectory = Path.Combine(srcDir, area);
            Assert.True(Directory.Exists(areaDirectory), $"Missing ownership folder ocr-service/src/{area}.");
            var projectPath = Path.Combine(areaDirectory, $"GoldSettle.Ocr.{area}.csproj");
            Assert.True(File.Exists(projectPath), $"Missing project ocr-service/src/{area}/GoldSettle.Ocr.{area}.csproj.");
            var project = File.ReadAllText(projectPath);
            AssertTextContains(project, "<TargetFramework>net10.0</TargetFramework>");
            Assert.DoesNotContain("<Compile Include=", project, StringComparison.OrdinalIgnoreCase);
            Assert.True(solution.Contains($"src\\{area}\\GoldSettle.Ocr.{area}.csproj", StringComparison.OrdinalIgnoreCase),
                $"Solution does not include src\\{area}\\GoldSettle.Ocr.{area}.csproj.");
        }

        foreach (var projectPath in Directory.GetFiles(srcDir, "*.csproj", SearchOption.AllDirectories))
        {
            var area = Path.GetFileName(Path.GetDirectoryName(projectPath));
            var projectName = Path.GetFileNameWithoutExtension(projectPath);
            Assert.Equal($"GoldSettle.Ocr.{area}", projectName);
            var project = File.ReadAllText(projectPath);
            Assert.DoesNotContain("<Compile Include=", project, StringComparison.OrdinalIgnoreCase);
        }

        var contractTestProject = Path.Combine(RepoRoot, "tests", "GoldSettle.Ocr.ContractTests", "GoldSettle.Ocr.ContractTests.csproj");
        Assert.True(File.Exists(contractTestProject), "Missing tests/GoldSettle.Ocr.ContractTests/GoldSettle.Ocr.ContractTests.csproj.");
        Assert.True(solution.Contains("GoldSettle.Ocr.ContractTests.csproj", StringComparison.OrdinalIgnoreCase));
        AssertTextContains(File.ReadAllText(contractTestProject), "<TargetFramework>net10.0</TargetFramework>");
        Assert.True(File.Exists(Path.Combine(ocrServiceDir, "contracts", "openapi.v1.json")));
        Assert.True(File.Exists(Path.Combine(ocrServiceDir, "contracts", "receipt-reading-v2.schema.json")));
        Assert.True(File.Exists(Path.Combine(ocrServiceDir, "README.md")));
    }

    private static void AssertTextContains(string actual, string expected, StringComparison comparison = StringComparison.Ordinal)
    {
        Assert.True(actual.Contains(expected, comparison), $"Expected text '{expected}' was not found.");
    }

    private static void AssertTextStartsWith(string actual, string expected)
    {
        Assert.True(actual.StartsWith(expected, StringComparison.Ordinal), $"Expected '{actual}' to start with '{expected}'.");
    }

    private static JsonDocument LoadExample(string fileName) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(ContractsDir, "examples", fileName)));

    private static JsonDocument Mutate(string exampleFile, Action<JsonObject> mutate)
    {
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(ContractsDir, "examples", exampleFile)))!.AsObject();
        mutate(root);
        return JsonDocument.Parse(root.ToJsonString());
    }

    private static JsonElement GetOperation(JsonElement root, string path, string method)
    {
        var paths = root.GetProperty("paths");
        Assert.True(paths.TryGetProperty(path, out var pathItem), $"Missing path {path}.");
        Assert.True(pathItem.TryGetProperty(method, out var operation), $"Missing operation {method} {path}.");
        return operation;
    }

    private static JsonElement GetResponse(JsonElement root, string path, string method, string status)
    {
        var responses = GetOperation(root, path, method).GetProperty("responses");
        Assert.True(responses.TryGetProperty(status, out var response), $"Missing response {status} for {method} {path}.");
        return Deref(root, response);
    }

    private static JsonElement GetResponseSchema(JsonElement root, string path, string method, string status, string contentType = "application/json")
    {
        var response = GetResponse(root, path, method, status);
        Assert.True(response.GetProperty("content").TryGetProperty(contentType, out var media),
            $"Missing {contentType} content for {status} {method} {path}.");
        return media.GetProperty("schema");
    }

    private static JsonElement Deref(JsonElement root, JsonElement element)
    {
        while (element.ValueKind == JsonValueKind.Object
               && element.TryGetProperty("$ref", out var referenceElement)
               && referenceElement.GetString() is string reference
               && reference.StartsWith("#/", StringComparison.Ordinal))
        {
            element = JsonSchemaSubsetValidator.ResolvePointer(root, reference);
        }
        return element;
    }

    private static void AssertProblemResponse(JsonElement root, string path, string method, string status)
    {
        var response = GetResponse(root, path, method, status);
        var content = response.GetProperty("content");
        Assert.True(content.TryGetProperty("application/problem+json", out var problem),
            $"Response {method} {path} {status} must use application/problem+json.");
        var schema = problem.GetProperty("schema");
        Assert.True(schema.TryGetProperty("$ref", out var reference) && reference.GetString() == "#/components/schemas/Problem",
            $"Response {method} {path} {status} must reference the Problem schema.");
    }

    private static void AssertProblemExample(JsonSchemaSubsetValidator validator, JsonElement root, JsonDocument example,
        int status, string code, string label)
    {
        var problemSchema = root.GetProperty("components").GetProperty("schemas").GetProperty("Problem");
        AssertValid(validator, example.RootElement, problemSchema, root, OpenApiPath, label);
        Assert.Equal(status, example.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(code, example.RootElement.GetProperty("code").GetString());
    }

    private static void AssertValid(JsonSchemaSubsetValidator validator, JsonElement instance, JsonElement schema,
        JsonElement schemaRoot, string schemaDocumentPath, string label)
    {
        var errors = validator.Validate(instance, schema, schemaRoot, schemaDocumentPath);
        Assert.True(errors.Count == 0, $"{label} failed schema validation: {string.Join("; ", errors)}");
    }

    private static void AssertNoRequiredSecurity(JsonElement operation)
    {
        Assert.False(operation.TryGetProperty("security", out var security) && security.GetArrayLength() > 0,
            "Health endpoint must not require authentication.");
    }

    private static void CollectExampleRefs(JsonElement element, List<string> references)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Name == "x-contract-examples" && property.Value.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in property.Value.EnumerateArray())
                    {
                        var value = item.GetString();
                        if (!string.IsNullOrEmpty(value))
                            references.Add(value);
                    }
                }
                else
                {
                    CollectExampleRefs(property.Value, references);
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                CollectExampleRefs(item, references);
        }
    }

    private static void AssertReadingSafety(JsonElement reading, string label)
    {
        Assert.Equal(2, reading.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("v1", reading.GetProperty("apiVersion").GetString());
        Assert.True(reading.GetProperty("reviewRequired").GetBoolean(), $"{label}: reviewRequired must be true for non-approved synthetic readings.");
        Assert.False(reading.GetProperty("autoApprovalEligible").GetBoolean(), $"{label}: synthetic readings must never be auto-approval eligible.");
        var outcome = reading.GetProperty("outcome").GetString();
        if (outcome == "review")
        {
            var totalSlips = 0;
            foreach (var page in reading.GetProperty("pages").EnumerateArray())
            {
                foreach (var slip in page.GetProperty("slips").EnumerateArray())
                {
                    totalSlips++;
                    Assert.Equal("min", slip.GetProperty("aggregation").GetString());
                    var criticalConfidence = slip.GetProperty("criticalConfidence").GetDouble();
                    Assert.InRange(criticalConfidence, 0.0, 1.0);
                    var template = slip.GetProperty("template");
                    if (template.ValueKind == JsonValueKind.Object)
                    {
                        if (template.GetProperty("bank").ValueKind == JsonValueKind.String)
                            AssertTextStartsWith(template.GetProperty("bank").GetString()!, "SYNTHETIC_");
                        if (template.GetProperty("form").ValueKind == JsonValueKind.String)
                            AssertTextStartsWith(template.GetProperty("form").GetString()!, "SYNTHETIC_");
                    }
                    foreach (var field in slip.GetProperty("fields").EnumerateObject())
                    {
                        var fieldValue = field.Value;
                        var state = fieldValue.GetProperty("state").GetString();
                        if (state == "value")
                        {
                            Assert.True(fieldValue.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String
                                && value.GetString()!.Length > 0, $"{label}: value field must carry a string.");
                            if (field.Name is "amount" or "fee")
                            {
                                Assert.Matches("^(0|[1-9][0-9]*)$", value.GetString()!);
                                Assert.Equal("IRR", fieldValue.GetProperty("unit").GetString());
                            }
                        }
                        else
                        {
                            Assert.True(!fieldValue.TryGetProperty("value", out var value) || value.ValueKind == JsonValueKind.Null,
                                $"{label}: {field.Name} in state {state} must withhold value (null/absent).");
                        }
                    }
                    var secondPass = slip.GetProperty("secondPass");
                    if (secondPass.GetProperty("used").GetBoolean()
                        && secondPass.GetProperty("engine").ValueKind == JsonValueKind.String)
                    {
                        var engine = secondPass.GetProperty("engine").GetString()!;
                        Assert.Contains(reading.GetProperty("engineVersions").EnumerateObject(),
                            item => item.Value.ValueKind == JsonValueKind.String && item.Value.GetString() == engine);
                    }
                }
            }
            Assert.True(totalSlips > 0, $"{label}: review reading must contain at least one slip.");
            Assert.Equal(reading.GetProperty("segmentation").GetProperty("slips").GetInt32(), totalSlips);
        }
        else if (outcome == "unavailable")
        {
            Assert.Equal(0, reading.GetProperty("pages").GetArrayLength());
            Assert.NotEqual(0, reading.GetProperty("unavailable").GetArrayLength());
        }
        else
        {
            Assert.Fail($"{label}: unexpected synthetic outcome '{outcome}'.");
        }
    }

    private static void AssertNoPrivateOrSecretContent(string content, string file)
    {
        foreach (var forbidden in new[]
                 {
                     "goldsettle.local.json", "D:\\Project", "D:/Project", "C:\\Users", "C:/Users",
                     "sample/", "\\sample\\", "/sample/"
                 })
        {
            Assert.False(content.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
                $"{file} contains private or local path content '{forbidden}'.");
        }
        Assert.False(Regex.IsMatch(content, @"(?i)\bBearer\s+[0-9a-f]{64}\b"),
            $"{file} contains a raw 64-hex Bearer credential.");
        foreach (Match match in Regex.Matches(content, @"[0-9a-fA-F]{64}"))
        {
            var prefixStart = match.Index - 7;
            var isDigest = prefixStart >= 0 &&
                           string.Equals(content.Substring(prefixStart, 7), "sha256:", StringComparison.Ordinal);
            Assert.True(isDigest, $"{file} contains a non-digest 64-hex literal at offset {match.Index}.");
        }
    }

    private static void AssertNoForbiddenKeys(JsonElement element, HashSet<string> forbiddenKeys, string file)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                Assert.False(forbiddenKeys.Contains(property.Name),
                    $"{file} contains forbidden bank-rule/threshold/secret property '{property.Name}'.");
                AssertNoForbiddenKeys(property.Value, forbiddenKeys, file);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                AssertNoForbiddenKeys(item, forbiddenKeys, file);
        }
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ocr-service", "contracts", "openapi.v1.json")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("Could not locate repository root containing ocr-service/contracts/openapi.v1.json.");
    }
}
