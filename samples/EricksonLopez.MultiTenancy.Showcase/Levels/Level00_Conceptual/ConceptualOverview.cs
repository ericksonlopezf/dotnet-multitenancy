// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Features;
using EricksonLopez.MultiTenancy.Serialization;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using EricksonLopez.Result;

namespace EricksonLopez.MultiTenancy.Showcase.Levels.Level00_Conceptual;

public static class ConceptualOverview
{
    public static void RunConceptualExamples()
    {
        Console.WriteLine("=== Level 0: Conceptual Overview ===");

        // 1. Strongly-typed TenantId backed by Guid (UUIDv7)
        TenantId newId = TenantId.NewId();
        TenantId parsedFromGuid = TenantId.Create(Guid.NewGuid());
        TenantId parsedFromString = TenantId.Create("11111111-1111-1111-1111-111111111111");
        TenantId parsedFromSpan = TenantId.Create("22222222-2222-2222-2222-222222222222".AsSpan());

        Console.WriteLine($"Generated TenantId: {newId}");
        Console.WriteLine($"Parsed TenantId (string / span): {parsedFromString} / {parsedFromSpan}");

        // 2. Safe railway-oriented parsing via Result<TenantId> (all three overloads)
        Result<TenantId> validResult = TenantId.From(Guid.NewGuid());
        Result<TenantId> validSpanResult = TenantId.From("33333333-3333-3333-3333-333333333333".AsSpan());
        Result<TenantId> invalidResult = TenantId.From("invalid-guid-string");
        Console.WriteLine($"Valid Result: {validResult.IsSuccess}, Span: {validSpanResult.IsSuccess}, Invalid: {invalidResult.IsFailure} ({invalidResult.Error.Code})");

        // 3. Zero-allocation TryCreate, Parse, TryParse & TryFormat (char + UTF-8 byte spans)
        _ = TenantId.TryCreate("22222222-2222-2222-2222-222222222222", out TenantId tryStrId);
        _ = TenantId.TryCreate("22222222-2222-2222-2222-222222222222".AsSpan(), out TenantId trySpanId);
        _ = TenantId.TryCreate(parsedFromGuid.Value, out TenantId tryGuidId);

        _ = TenantId.Parse(tryStrId.ToString("D", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        _ = TenantId.Parse(trySpanId.ToString().AsSpan(), CultureInfo.InvariantCulture);
        _ = TenantId.TryParse(tryStrId.ToString(), CultureInfo.InvariantCulture, out _);
        _ = TenantId.TryParse(tryStrId.ToString().AsSpan(), CultureInfo.InvariantCulture, out _);

        Span<char> charBuf = stackalloc char[36];
        _ = tryGuidId.TryFormat(charBuf, out _);
        _ = tryGuidId.TryFormat(charBuf, out _, "N".AsSpan());
        _ = tryGuidId.TryFormat(charBuf, out _, "D".AsSpan(), CultureInfo.InvariantCulture);

        Span<byte> utf8Buf = stackalloc byte[36];
        _ = tryGuidId.TryFormat(utf8Buf, out _);
        _ = tryGuidId.TryFormat(utf8Buf, out _, "N".AsSpan());
        _ = tryGuidId.TryFormat(utf8Buf, out _, "D".AsSpan(), CultureInfo.InvariantCulture);

        // 4. Value equality, ordering, and explicit/implicit Guid conversions
        TenantId idA = TenantId.Create("11111111-1111-1111-1111-111111111111");
        TenantId idB = (TenantId)idA.Value;
        Guid rawGuid = idA;
        _ = idA == idB;
        _ = idA != newId;
        _ = idA < newId;
        _ = idA <= idB;
        _ = newId > idA;
        _ = idB >= idA;
        _ = idA.CompareTo(idB);
        _ = idA.CompareTo((object)idB);
        Console.WriteLine($"Implicit Guid roundtrip: {rawGuid == idA.Value}, Empty.IsEmpty={TenantId.Empty.IsEmpty}");

        // 5. TenantInfo metadata record (both constructor forms + Properties)
        var tenantInfo = new TenantInfo(
            id: idA,
            name: "acme-corp",
            connectionString: "Host=db.acme.internal;Database=acme;",
            isActive: true);
        var defaultInfo = new TenantInfo
        {
            Id = idB,
            Name = "acme-default",
            IsActive = true,
            Properties = new Dictionary<string, string> { ["Tier"] = "Enterprise" }
        };
        Console.WriteLine($"TenantInfo created: {tenantInfo.Name}, Properties={defaultInfo.Properties.Count}");

        // 6. Standardized Domain Errors & All TenantResolutionSource values
        Error notFoundErr = TenantErrors.NotFound(idA);
        Error inactiveErr = TenantErrors.Inactive(idA);
        Error unresolvedErr = TenantErrors.Unresolved;
        Error invalidErr = TenantErrors.InvalidId("bad");
        Error stratErr = TenantErrors.StrategyFailed("Header", "Missing header");
        Console.WriteLine($"Errors: {notFoundErr.Code}, {inactiveErr.Code}, {unresolvedErr.Code}, {invalidErr.Code}, {stratErr.Code}");

        foreach (var src in Enum.GetValues<TenantResolutionSource>())
        {
            _ = src.ToString();
        }

        // 7. 5-Plane ExecutionPlane enum & zero-allocation wire code helpers
        foreach (var plane in Enum.GetValues<ExecutionPlane>())
        {
            var code = plane.ToWireCode();
            if (!string.IsNullOrEmpty(code))
            {
                _ = ExecutionPlaneExtensions.TryParseWireCode(code, out _);
                _ = ExecutionPlaneExtensions.TryParseWireCode(code.AsSpan(), out _);
            }
        }

        // 8. FeatureFlag value object
        var flag = new FeatureFlag("billing.multi-currency");
        var emptyFlag = new FeatureFlag();
        Console.WriteLine($"FeatureFlag='{flag.Code}', Empty={emptyFlag.IsEmpty}, Equal={flag == new FeatureFlag("BILLING.MULTI-CURRENCY")}, NotEqual={flag != emptyFlag}");

        // 9. Native AOT System.Text.Json serialization (value + dictionary property-name converter)
        string serialized = JsonSerializer.Serialize(idA, ShowcaseJsonContext.Default.TenantId);
        TenantId deserialized = JsonSerializer.Deserialize(serialized, ShowcaseJsonContext.Default.TenantId);

        var dict = new Dictionary<TenantId, string> { [idA] = "acme-corp" };
        string dictJson = JsonSerializer.Serialize(dict, ShowcaseJsonContext.Default.DictionaryTenantIdString);
        var roundTrippedDict = JsonSerializer.Deserialize(dictJson, ShowcaseJsonContext.Default.DictionaryTenantIdString);

        // Exercise direct TenantIdJsonConverter (including ReadAsPropertyName / WriteAsPropertyName) & TenantIdTypeConverter contracts
        var converter = new TenantIdJsonConverter();
        var directJsonOpts = new JsonSerializerOptions();
        directJsonOpts.Converters.Add(converter);

        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            converter.WriteAsPropertyName(writer, idA, directJsonOpts);
            writer.WriteStringValue("acme-corp");
            writer.WriteEndObject();
        }

        var reader = new Utf8JsonReader(buffer.WrittenSpan);
        while (reader.Read() && reader.TokenType != JsonTokenType.PropertyName) { }
        var propTenantId = converter.ReadAsPropertyName(ref reader, typeof(TenantId), directJsonOpts);

        var typeConverter = new TenantIdTypeConverter();
        _ = typeConverter.CanConvertFrom(null, typeof(string));
        _ = typeConverter.CanConvertTo(null, typeof(Guid));
        var convertedFromStr = (TenantId)typeConverter.ConvertFrom(null, CultureInfo.InvariantCulture, idA.ToString())!;
        var convertedToGuid = (Guid)typeConverter.ConvertTo(null, CultureInfo.InvariantCulture, convertedFromStr, typeof(Guid))!;
        var componentConverter = TypeDescriptor.GetConverter(typeof(TenantId));

        Console.WriteLine($"AOT JSON roundtrip={deserialized == idA}, DictCount={roundTrippedDict?.Count}, PropKey={propTenantId == idA}, TypeConverter={convertedToGuid == idA.Value} ({componentConverter.GetType().Name})");
    }
}
