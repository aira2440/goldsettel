using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GoldSettle.Ocr.ContractTests;

/// <summary>
/// Small, dependency-free JSON Schema draft 2020-12 subset evaluator used only by the
/// synthetic OCR contract workflow tests. It evaluates the keywords used by
/// ocr-service/contracts/receipt-reading-v2.schema.json and openapi.v1.json.
/// </summary>
internal sealed class JsonSchemaSubsetValidator : IDisposable
{
    private readonly Dictionary<string, JsonDocument> _externalDocuments = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> Validate(JsonElement instance, JsonElement schema, JsonElement schemaRoot, string schemaDocumentPath)
    {
        var errors = new List<string>();
        ValidateNode(instance, schema, schemaRoot, schemaDocumentPath, "$", errors);
        return errors;
    }

    public static JsonElement ResolvePointer(JsonElement root, string pointer)
    {
        if (string.IsNullOrEmpty(pointer) || pointer == "#")
            return root;

        var path = pointer;
        if (path.StartsWith("#", StringComparison.Ordinal))
            path = path[1..];
        if (path.StartsWith("/", StringComparison.Ordinal))
            path = path[1..];
        if (path.Length == 0)
            return root;

        var current = root;
        foreach (var rawToken in path.Split('/'))
        {
            var token = Uri.UnescapeDataString(rawToken)
                .Replace("~1", "/", StringComparison.Ordinal)
                .Replace("~0", "~", StringComparison.Ordinal);
            if (current.ValueKind == JsonValueKind.Object)
            {
                if (!current.TryGetProperty(token, out current))
                    throw new InvalidOperationException($"JSON pointer segment '{token}' was not found in '{pointer}'.");
            }
            else if (current.ValueKind == JsonValueKind.Array)
            {
                if (!int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index < 0 || index >= current.GetArrayLength())
                    throw new InvalidOperationException($"JSON pointer array index '{token}' is invalid in '{pointer}'.");
                current = current[index];
            }
            else
            {
                throw new InvalidOperationException($"JSON pointer '{pointer}' cannot traverse a {current.ValueKind} value.");
            }
        }

        return current;
    }

    public void Dispose()
    {
        foreach (var document in _externalDocuments.Values)
            document.Dispose();
        _externalDocuments.Clear();
    }

    private JsonElement ResolveReference(string reference, JsonElement currentRoot, string currentPath,
        out JsonElement targetRoot, out string targetPath)
    {
        var hash = reference.IndexOf('#');
        var filePart = hash >= 0 ? reference[..hash] : reference;
        var pointer = hash >= 0 ? reference[hash..] : string.Empty;

        if (filePart.Length == 0)
        {
            targetRoot = currentRoot;
            targetPath = currentPath;
            return ResolvePointer(currentRoot, pointer);
        }

        if (filePart.Contains("://", StringComparison.Ordinal) || Path.IsPathRooted(filePart))
            throw new InvalidOperationException($"Only relative file references are supported by the contract validator: '{reference}'.");

        var baseDirectory = Path.GetDirectoryName(currentPath)
            ?? throw new InvalidOperationException($"Schema document path has no directory: '{currentPath}'.");
        var fullPath = Path.GetFullPath(Path.Combine(baseDirectory, filePart.Replace('/', Path.DirectorySeparatorChar)));
        var document = LoadDocument(fullPath);
        targetRoot = document.RootElement;
        targetPath = fullPath;
        return ResolvePointer(targetRoot, pointer);
    }

    private JsonDocument LoadDocument(string fullPath)
    {
        if (_externalDocuments.TryGetValue(fullPath, out var document))
            return document;
        if (!File.Exists(fullPath))
            throw new InvalidOperationException($"Referenced schema document does not exist: '{fullPath}'.");
        document = JsonDocument.Parse(File.ReadAllText(fullPath));
        _externalDocuments[fullPath] = document;
        return document;
    }

    private void ValidateNode(JsonElement instance, JsonElement schema, JsonElement schemaRoot, string schemaPath,
        string instancePath, List<string> errors)
    {
        if (schema.ValueKind == JsonValueKind.True)
            return;
        if (schema.ValueKind == JsonValueKind.False)
        {
            errors.Add($"{instancePath}: schema is false");
            return;
        }
        if (schema.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{instancePath}: schema must be an object or boolean");
            return;
        }

        if (schema.TryGetProperty("$ref", out var referenceElement) && referenceElement.ValueKind == JsonValueKind.String)
        {
            var target = ResolveReference(referenceElement.GetString()!, schemaRoot, schemaPath,
                out var targetRoot, out var targetPath);
            ValidateNode(instance, target, targetRoot, targetPath, instancePath, errors);
        }

        if (schema.TryGetProperty("type", out var typeElement))
        {
            var allowedTypes = typeElement.ValueKind == JsonValueKind.String
                ? new[] { typeElement.GetString()! }
                : typeElement.EnumerateArray().Select(item => item.GetString()!).ToArray();
            if (!allowedTypes.Any(type => MatchesType(instance, type)))
            {
                errors.Add($"{instancePath}: expected type {string.Join("|", allowedTypes)} but found {instance.ValueKind}");
                return;
            }
        }

        if (schema.TryGetProperty("const", out var constElement) && !JsonEquals(instance, constElement))
            errors.Add($"{instancePath}: expected const {constElement.GetRawText()} but found {instance.GetRawText()}");

        if (schema.TryGetProperty("enum", out var enumElement) && enumElement.ValueKind == JsonValueKind.Array
            && !enumElement.EnumerateArray().Any(candidate => JsonEquals(instance, candidate)))
        {
            errors.Add($"{instancePath}: value {instance.GetRawText()} is not in enum");
        }

        if (instance.ValueKind == JsonValueKind.String)
        {
            var value = instance.GetString()!;
            if (schema.TryGetProperty("minLength", out var minLength) && value.Length < minLength.GetInt32())
                errors.Add($"{instancePath}: string length {value.Length} is below minLength {minLength.GetInt32()}");
            if (schema.TryGetProperty("maxLength", out var maxLength) && value.Length > maxLength.GetInt32())
                errors.Add($"{instancePath}: string length {value.Length} exceeds maxLength {maxLength.GetInt32()}");
            if (schema.TryGetProperty("pattern", out var pattern) && pattern.ValueKind == JsonValueKind.String
                && !Regex.IsMatch(value, pattern.GetString()!, RegexOptions.CultureInvariant))
            {
                errors.Add($"{instancePath}: string does not match pattern {pattern.GetString()}");
            }
        }

        if (instance.ValueKind == JsonValueKind.Number && TryGetDecimal(instance, out var number))
        {
            if (schema.TryGetProperty("minimum", out var minimum) && TryGetDecimal(minimum, out var minimumValue)
                && number < minimumValue)
            {
                errors.Add($"{instancePath}: {number} is below minimum {minimumValue}");
            }
            if (schema.TryGetProperty("maximum", out var maximum) && TryGetDecimal(maximum, out var maximumValue)
                && number > maximumValue)
            {
                errors.Add($"{instancePath}: {number} exceeds maximum {maximumValue}");
            }
            if (schema.TryGetProperty("exclusiveMinimum", out var exclusiveMinimum)
                && exclusiveMinimum.ValueKind == JsonValueKind.Number
                && TryGetDecimal(exclusiveMinimum, out var exclusiveMinimumValue)
                && number <= exclusiveMinimumValue)
            {
                errors.Add($"{instancePath}: {number} is not above exclusiveMinimum {exclusiveMinimumValue}");
            }
            if (schema.TryGetProperty("exclusiveMaximum", out var exclusiveMaximum)
                && exclusiveMaximum.ValueKind == JsonValueKind.Number
                && TryGetDecimal(exclusiveMaximum, out var exclusiveMaximumValue)
                && number >= exclusiveMaximumValue)
            {
                errors.Add($"{instancePath}: {number} is not below exclusiveMaximum {exclusiveMaximumValue}");
            }
        }

        if (instance.ValueKind == JsonValueKind.Array)
        {
            var length = instance.GetArrayLength();
            if (schema.TryGetProperty("minItems", out var minItems) && length < minItems.GetInt32())
                errors.Add($"{instancePath}: array length {length} is below minItems {minItems.GetInt32()}");
            if (schema.TryGetProperty("maxItems", out var maxItems) && length > maxItems.GetInt32())
                errors.Add($"{instancePath}: array length {length} exceeds maxItems {maxItems.GetInt32()}");
            if (schema.TryGetProperty("uniqueItems", out var uniqueItems) && uniqueItems.ValueKind == JsonValueKind.True)
            {
                for (var i = 0; i < length; i++)
                {
                    for (var j = i + 1; j < length; j++)
                    {
                        if (JsonEquals(instance[i], instance[j]))
                            errors.Add($"{instancePath}: array items at {i} and {j} are not unique");
                    }
                }
            }
            if (schema.TryGetProperty("items", out var itemsSchema))
            {
                var index = 0;
                foreach (var item in instance.EnumerateArray())
                {
                    ValidateNode(item, itemsSchema, schemaRoot, schemaPath, $"{instancePath}[{index}]", errors);
                    index++;
                }
            }
        }

        if (instance.ValueKind == JsonValueKind.Object)
        {
            if (schema.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array)
            {
                foreach (var nameElement in required.EnumerateArray())
                {
                    var name = nameElement.GetString()!;
                    if (!instance.TryGetProperty(name, out _))
                        errors.Add($"{instancePath}: missing required property '{name}'");
                }
            }

            var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            if (schema.TryGetProperty("properties", out var propertiesElement) && propertiesElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in propertiesElement.EnumerateObject())
                {
                    properties[property.Name] = property.Value;
                    if (instance.TryGetProperty(property.Name, out var propertyValue))
                        ValidateNode(propertyValue, property.Value, schemaRoot, schemaPath,
                            $"{instancePath}.{property.Name}", errors);
                }
            }

            var patterns = new List<(Regex Pattern, JsonElement Schema)>();
            if (schema.TryGetProperty("patternProperties", out var patternProperties)
                && patternProperties.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in patternProperties.EnumerateObject())
                {
                    var regex = new Regex(property.Name, RegexOptions.CultureInvariant);
                    patterns.Add((regex, property.Value));
                    foreach (var actual in instance.EnumerateObject())
                    {
                        if (regex.IsMatch(actual.Name))
                            ValidateNode(actual.Value, property.Value, schemaRoot, schemaPath,
                                $"{instancePath}.{actual.Name}", errors);
                    }
                }
            }

            if (schema.TryGetProperty("additionalProperties", out var additionalProperties))
            {
                foreach (var actual in instance.EnumerateObject())
                {
                    if (properties.ContainsKey(actual.Name))
                        continue;
                    if (patterns.Any(pattern => pattern.Pattern.IsMatch(actual.Name)))
                        continue;
                    if (additionalProperties.ValueKind == JsonValueKind.False)
                    {
                        errors.Add($"{instancePath}: additional property '{actual.Name}' is not allowed");
                    }
                    else if (additionalProperties.ValueKind is JsonValueKind.Object or JsonValueKind.True)
                    {
                        ValidateNode(actual.Value, additionalProperties, schemaRoot, schemaPath,
                            $"{instancePath}.{actual.Name}", errors);
                    }
                }
            }

            if (schema.TryGetProperty("minProperties", out var minProperties)
                && instance.EnumerateObject().Count() < minProperties.GetInt32())
            {
                errors.Add($"{instancePath}: property count is below minProperties {minProperties.GetInt32()}");
            }
            if (schema.TryGetProperty("maxProperties", out var maxProperties)
                && instance.EnumerateObject().Count() > maxProperties.GetInt32())
            {
                errors.Add($"{instancePath}: property count exceeds maxProperties {maxProperties.GetInt32()}");
            }
        }

        if (schema.TryGetProperty("allOf", out var allOf) && allOf.ValueKind == JsonValueKind.Array)
        {
            foreach (var subSchema in allOf.EnumerateArray())
                ValidateNode(instance, subSchema, schemaRoot, schemaPath, instancePath, errors);
        }

        if (schema.TryGetProperty("anyOf", out var anyOf) && anyOf.ValueKind == JsonValueKind.Array
            && !anyOf.EnumerateArray().Any(subSchema => IsValid(instance, subSchema, schemaRoot, schemaPath)))
        {
            errors.Add($"{instancePath}: value does not match any anyOf schema");
        }

        if (schema.TryGetProperty("oneOf", out var oneOf) && oneOf.ValueKind == JsonValueKind.Array)
        {
            var matches = oneOf.EnumerateArray().Count(subSchema => IsValid(instance, subSchema, schemaRoot, schemaPath));
            if (matches != 1)
                errors.Add($"{instancePath}: value matches {matches} oneOf schemas instead of exactly 1");
        }

        if (schema.TryGetProperty("not", out var notSchema) && IsValid(instance, notSchema, schemaRoot, schemaPath))
            errors.Add($"{instancePath}: value must not match the 'not' schema");

        if (schema.TryGetProperty("if", out var ifSchema))
        {
            var conditionHolds = IsValid(instance, ifSchema, schemaRoot, schemaPath);
            if (conditionHolds && schema.TryGetProperty("then", out var thenSchema))
                ValidateNode(instance, thenSchema, schemaRoot, schemaPath, instancePath, errors);
            else if (!conditionHolds && schema.TryGetProperty("else", out var elseSchema))
                ValidateNode(instance, elseSchema, schemaRoot, schemaPath, instancePath, errors);
        }
    }

    private bool IsValid(JsonElement instance, JsonElement schema, JsonElement schemaRoot, string schemaPath)
    {
        var errors = new List<string>();
        ValidateNode(instance, schema, schemaRoot, schemaPath, "$", errors);
        return errors.Count == 0;
    }

    private static bool MatchesType(JsonElement instance, string type) => type switch
    {
        "object" => instance.ValueKind == JsonValueKind.Object,
        "array" => instance.ValueKind == JsonValueKind.Array,
        "string" => instance.ValueKind == JsonValueKind.String,
        "boolean" => instance.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => instance.ValueKind == JsonValueKind.Null,
        "number" => instance.ValueKind == JsonValueKind.Number,
        "integer" => instance.ValueKind == JsonValueKind.Number && TryGetDecimal(instance, out var number)
            && decimal.Truncate(number) == number,
        _ => throw new InvalidOperationException($"Unsupported JSON Schema type '{type}'.")
    };

    private static bool TryGetDecimal(JsonElement element, out decimal value)
    {
        if (element.ValueKind == JsonValueKind.Number)
            return decimal.TryParse(element.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        value = 0;
        return false;
    }

    private static bool JsonEquals(JsonElement left, JsonElement right)
    {
        if (left.ValueKind != right.ValueKind)
            return false;

        switch (left.ValueKind)
        {
            case JsonValueKind.Object:
                var count = 0;
                foreach (var property in left.EnumerateObject())
                {
                    count++;
                    if (!right.TryGetProperty(property.Name, out var other) || !JsonEquals(property.Value, other))
                        return false;
                }
                return count == right.EnumerateObject().Count();
            case JsonValueKind.Array:
                if (left.GetArrayLength() != right.GetArrayLength())
                    return false;
                for (var i = 0; i < left.GetArrayLength(); i++)
                {
                    if (!JsonEquals(left[i], right[i]))
                        return false;
                }
                return true;
            case JsonValueKind.String:
                return left.GetString() == right.GetString();
            case JsonValueKind.Number:
                return TryGetDecimal(left, out var leftNumber) && TryGetDecimal(right, out var rightNumber)
                    ? leftNumber == rightNumber
                    : left.GetRawText() == right.GetRawText();
            case JsonValueKind.True:
            case JsonValueKind.False:
            case JsonValueKind.Null:
                return true;
            default:
                return false;
        }
    }
}