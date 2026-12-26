// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.Features;
using EricksonLopez.MultiTenancy.Serialization;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public sealed class MtAdvForensicRedGreenTests
{
    private sealed class StubPlaneContext : IMultiPlaneContext
    {
        public ExecutionPlane Plane { get; init; }
        public TenantId TenantId { get; init; }
        public Guid? CompanyId { get; init; }
        public Guid? BranchId { get; init; }
        public Guid? UserId { get; init; }
        public Guid? ServicePrincipalId { get; init; }
        public string? CorrelationId { get; init; }
        public bool IsAuthenticated { get; init; } = true;
        public bool IsBackgroundExecution { get; init; }
    }

    private sealed class RogueTenantContext(ITenantInfo? tenant, bool isResolved) : ITenantContext
    {
        public ITenantInfo? Tenant { get; } = tenant;
        public bool IsResolved { get; } = isResolved;
        public TenantResolutionSource Source => TenantResolutionSource.Header;
    }

    private sealed class BufferSegment : ReadOnlySequenceSegment<byte>
    {
        public BufferSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public BufferSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new BufferSegment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }

    private static ReadOnlySequence<byte> CreateMultiSegmentUtf8(string text, int splitAt)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var first = new BufferSegment(bytes.AsMemory(0, splitAt));
        var last = first.Append(bytes.AsMemory(splitAt));
        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    [Fact]
    public void MT_ADV_001_TenantId_AdversarialPrimitivesFormattingTypeConverterAndRedaction()
    {
        // Default struct, Guid.Empty constructor and explicit cast
        TenantId defaultId = default;
        defaultId.IsEmpty.Should().BeTrue();
        defaultId.Value.Should().Be(Guid.Empty);
        defaultId.Should().Be(TenantId.Empty);
        (defaultId == TenantId.Empty).Should().BeTrue();
        (defaultId != TenantId.Empty).Should().BeFalse();

        var castEmpty = (TenantId)Guid.Empty;
        castEmpty.IsEmpty.Should().BeTrue();
        castEmpty.GetHashCode().Should().Be(TenantId.Empty.GetHashCode());

        var g1 = Guid.Parse("12345678-1234-1234-1234-123456789abc");
        var g2 = Guid.Parse("87654321-4321-4321-4321-cba987654321");
        var id1 = TenantId.Create(g1);
        var id1Copy = TenantId.Create(g1);
        var id2 = TenantId.Create(g2);

        id1.Equals(id1Copy).Should().BeTrue();
        id1.Equals((object?)id1Copy).Should().BeTrue();
        id1.Equals((object?)"not-a-tenant-id").Should().BeFalse();
        id1.Equals((object?)null).Should().BeFalse();
        (id1 == id1Copy).Should().BeTrue();
        (id1 != id2).Should().BeTrue();
        id1.GetHashCode().Should().Be(id1Copy.GetHashCode());

        // IFormattable, ISpanFormattable, IUtf8SpanFormattable
        id1.ToString("N", CultureInfo.InvariantCulture).Should().Be(g1.ToString("N"));
        id1.ToString("B", CultureInfo.InvariantCulture).Should().Be(g1.ToString("B"));

        Span<char> charBuf = stackalloc char[32];
        id1.TryFormat(charBuf, out var charsWritten, "N").Should().BeTrue();
        charsWritten.Should().Be(32);
        new string(charBuf).Should().Be(g1.ToString("N"));
        id1.TryFormat(charBuf, out _, "N", CultureInfo.InvariantCulture).Should().BeTrue();

        Span<char> tinyChars = stackalloc char[10];
        id1.TryFormat(tinyChars, out _).Should().BeFalse();

        Span<byte> utf8Buf = stackalloc byte[36];
        id1.TryFormat(utf8Buf, out var bytesWritten, "D").Should().BeTrue();
        bytesWritten.Should().Be(36);
        Encoding.UTF8.GetString(utf8Buf).Should().Be(g1.ToString("D"));
        id1.TryFormat(utf8Buf, out _, "D", CultureInfo.InvariantCulture).Should().BeTrue();

        Span<byte> tinyBytes = stackalloc byte[10];
        id1.TryFormat(tinyBytes, out _).Should().BeFalse();

        // TenantIdTypeConverter via TypeDescriptor
        var converter = TypeDescriptor.GetConverter(typeof(TenantId));
        converter.Should().BeOfType<TenantIdTypeConverter>();
        converter.CanConvertFrom(typeof(string)).Should().BeTrue();
        converter.CanConvertFrom(typeof(Guid)).Should().BeTrue();
        converter.CanConvertFrom(typeof(int)).Should().BeFalse();
        converter.CanConvertTo(typeof(string)).Should().BeTrue();
        converter.CanConvertTo(typeof(Guid)).Should().BeTrue();
        converter.CanConvertTo(typeof(int)).Should().BeFalse();

        var convertedFromStr = (TenantId)converter.ConvertFromInvariantString(g1.ToString("D"))!;
        convertedFromStr.Should().Be(id1);

        var convertedFromGuid = (TenantId)converter.ConvertFrom(null, CultureInfo.InvariantCulture, g1)!;
        convertedFromGuid.Should().Be(id1);

        converter.ConvertToInvariantString(id1).Should().Be(g1.ToString("D"));
        converter.ConvertTo(null, CultureInfo.InvariantCulture, id1, typeof(Guid)).Should().Be(g1);

        Action emptyGuidConvert = () => converter.ConvertFromInvariantString("00000000-0000-0000-0000-000000000000");
        emptyGuidConvert.Should().Throw<FormatException>();

        Action emptyRawGuidConvert = () => converter.ConvertFrom(null, CultureInfo.InvariantCulture, Guid.Empty);
        emptyRawGuidConvert.Should().Throw<ArgumentException>();

        Action unsupportedFrom = () => converter.ConvertFrom(null, CultureInfo.InvariantCulture, 42);
        unsupportedFrom.Should().Throw<NotSupportedException>();

        Action unsupportedTo = () => converter.ConvertTo(null, CultureInfo.InvariantCulture, id1, typeof(int));
        unsupportedTo.Should().Throw<NotSupportedException>();

        Action nullDestType = () => converter.ConvertTo(null, CultureInfo.InvariantCulture, id1, null!);
        nullDestType.Should().Throw<ArgumentNullException>();

        // CA-13: Cap reflected untrusted value length <= 64 chars and scrub control chars
        var hugePayload = "Bearer eyJhbGciOiJIUzI1NiJ9.\r\n\0" + new string('A', 500);
        var invalidErr = TenantErrors.InvalidId(hugePayload);
        invalidErr.Description.Length.Should().BeLessThanOrEqualTo(64 + "' is not a valid tenant identifier.".Length + 1);
        invalidErr.Description.Should().NotContain("\r").And.NotContain("\n").And.NotContain("\0");
        invalidErr.Description.Should().Contain("...");

        var fromHugeSpan = TenantId.From(hugePayload.AsSpan());
        fromHugeSpan.IsFailure.Should().BeTrue();
        fromHugeSpan.Error.Description.Should().Contain("...").And.NotContain("\n");
    }

    [Fact]
    public void MT_ADV_002_TddRedRefutation_TenantIdJsonConverter_DirectReadNonStringMultiSegmentAndDictionaryKey()
    {
        var converter = new TenantIdJsonConverter();

        // Direct Read() on every non-string/non-null token throws JsonException directly (never InvalidOperationException)
        foreach (var rawToken in new[] { "123", "true", "false", "{}", "[]" })
        {
            var tokenReader = new Utf8JsonReader(Encoding.UTF8.GetBytes(rawToken));
            tokenReader.Read();
            JsonException? caught = null;
            try
            {
                _ = converter.Read(ref tokenReader, typeof(TenantId), JsonSerializerOptions.Default);
            }
            catch (JsonException ex)
            {
                caught = ex;
            }

            caught.Should().NotBeNull();
        }

        // Dictionary<TenantId, string> round-trip
        var tid = TenantId.NewId();
        var dict = new Dictionary<TenantId, string> { [tid] = "acme" };
        var json = JsonSerializer.Serialize(dict);
        var roundTrip = JsonSerializer.Deserialize<Dictionary<TenantId, string>>(json);
        roundTrip.Should().NotBeNull();
        roundTrip![tid].Should().Be("acme");

        // Reject empty GUID or malformed dictionary keys
        Action deserializeEmptyKey = () => JsonSerializer.Deserialize<Dictionary<TenantId, string>>("{\"00000000-0000-0000-0000-000000000000\":\"acme\"}");
        deserializeEmptyKey.Should().Throw<JsonException>();

        Action deserializeWhitespaceKey = () => JsonSerializer.Deserialize<Dictionary<TenantId, string>>("{\"   \":\"acme\"}");
        deserializeWhitespaceKey.Should().Throw<JsonException>();

        Action deserializeMalformedKey = () => JsonSerializer.Deserialize<Dictionary<TenantId, string>>("{\"not-a-guid\":\"acme\"}");
        deserializeMalformedKey.Should().Throw<JsonException>();

        // Direct ReadAsPropertyName on non-PropertyName token & WriteAsPropertyName null guard
        var nonPropReader = new Utf8JsonReader("\"11111111-1111-1111-1111-111111111111\""u8);
        nonPropReader.Read();
        JsonException? nonPropEx = null;
        try
        {
            _ = converter.ReadAsPropertyName(ref nonPropReader, typeof(TenantId), JsonSerializerOptions.Default);
        }
        catch (JsonException ex)
        {
            nonPropEx = ex;
        }

        nonPropEx.Should().NotBeNull();

        Action nullPropWriter = () => converter.WriteAsPropertyName(null!, tid, JsonSerializerOptions.Default);
        nullPropWriter.Should().Throw<ArgumentNullException>();

        // Multi-segment ReadOnlySequence<byte> (Kestrel fragmented buffer simulation)
        var multiSegValid = CreateMultiSegmentUtf8($"\"{tid:D}\"", 10);
        var multiSegReader = new Utf8JsonReader(multiSegValid);
        multiSegReader.Read();
        converter.Read(ref multiSegReader, typeof(TenantId), JsonSerializerOptions.Default).Should().Be(tid);

        // Multi-segment N-format GUID (exercises stackalloc CopyString fallback)
        var multiSegNFormat = CreateMultiSegmentUtf8($"\"{tid:N}\"", 8);
        var multiSegNReader = new Utf8JsonReader(multiSegNFormat);
        multiSegNReader.Read();
        converter.Read(ref multiSegNReader, typeof(TenantId), JsonSerializerOptions.Default).Should().Be(tid);

        // Multi-segment whitespace & >68-byte whitespace
        var multiSegWs = CreateMultiSegmentUtf8("\"     \"", 3);
        var multiSegWsReader = new Utf8JsonReader(multiSegWs);
        multiSegWsReader.Read();
        converter.Read(ref multiSegWsReader, typeof(TenantId), JsonSerializerOptions.Default).Should().Be(TenantId.Empty);

        var longWs = "\"" + new string(' ', 80) + "\"";
        JsonSerializer.Deserialize<TenantId>(longWs).Should().Be(TenantId.Empty);

        var longInvalid = "\"" + new string('x', 90) + "\"";
        Action actLongInvalid = () => JsonSerializer.Deserialize<TenantId>(longInvalid);
        actLongInvalid.Should().Throw<JsonException>();

        // Multi-segment dictionary key
        var multiSegDict = CreateMultiSegmentUtf8($"{{\"{tid:D}\":\"globex\"}}", 12);
        var multiSegDictReader = new Utf8JsonReader(multiSegDict);
        JsonSerializer.Deserialize<Dictionary<TenantId, string>>(ref multiSegDictReader)![tid].Should().Be("globex");

        // Escaped UTF-8 string value & property name
        var escapedGuidJson = $"\"\\u003{tid.ToString("D")[0]}{tid.ToString("D")[1..]}\"";
        if (char.IsDigit(tid.ToString("D")[0]))
        {
            JsonSerializer.Deserialize<TenantId>(escapedGuidJson).Should().Be(tid);
        }
    }

    [Fact]
    public void MT_ADV_003_TddRedRefutation_TenantInfoProperties_MustBeDeeplyImmutableAndRedactConnectionString()
    {
        var source = new Dictionary<string, string> { ["tier"] = "standard" };
        var tenant = new TenantInfo(TenantId.NewId(), "acme", "Host=db;Password=SuperSecretPassword123!")
        {
            Properties = source
        };

        source["tier"] = "enterprise-hijacked";
        tenant.Properties["tier"].Should().Be("standard");

        var mutable = (IDictionary<string, string>)tenant.Properties;
        Action mutateSet = () => mutable["tier"] = "tampered";
        mutateSet.Should().Throw<NotSupportedException>();
        Action mutateAdd = () => mutable.Add("admin", "true");
        mutateAdd.Should().Throw<NotSupportedException>();
        Action mutateClear = () => mutable.Clear();
        mutateClear.Should().Throw<NotSupportedException>();

        var cloned = tenant with { Name = "acme-renamed" };
        ((IDictionary<string, string>)cloned.Properties).IsReadOnly.Should().BeTrue();

        var nullPropsTenant = new TenantInfo(TenantId.NewId(), "null-props") { Properties = null! };
        nullPropsTenant.Properties.Should().NotBeNull().And.BeEmpty();

        tenant.ToString().Should().NotContain("SuperSecretPassword123!");
        tenant.ToString().Should().Contain("ConnectionString = [REDACTED]");

        var noConnTenant = new TenantInfo(TenantId.NewId(), "no-conn");
        noConnTenant.ToString().Should().NotContain("[REDACTED]");
    }

    [Fact]
    public void MT_ADV_004_005_006_007_008_TddRedRefutation_MultiPlaneContextValidator_StrictInvariants()
    {
        var tid = TenantId.NewId();
        var cid = Guid.NewGuid();
        var bid = Guid.NewGuid();
        var uid = Guid.NewGuid();
        var spid = Guid.NewGuid();

        // MT-ADV-004: Control plane rejects BranchId, !IsAuthenticated, and any Guid.Empty
        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.Control,
            BranchId = bid,
            UserId = uid,
            IsAuthenticated = true
        }).Error.Code.Should().Be(MultiPlaneErrors.ControlPlaneContaminated.Code);

        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.Control,
            UserId = uid,
            IsAuthenticated = false
        }).Error.Code.Should().Be(MultiPlaneErrors.UnauthenticatedPrincipal.Code);

        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.Control,
            UserId = Guid.Empty,
            IsAuthenticated = true
        }).Error.Code.Should().Be(MultiPlaneErrors.EmptyIdentifierProhibited.Code);

        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.Control,
            CompanyId = Guid.Empty,
            IsAuthenticated = true
        }).Error.Code.Should().Be(MultiPlaneErrors.ControlPlaneContaminated.Code);

        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.Control,
            ServicePrincipalId = Guid.Empty,
            IsAuthenticated = true
        }).Error.Code.Should().Be(MultiPlaneErrors.ControlPlaneContaminated.Code);

        // MT-ADV-005 & MT-ADV-007: M2M rejects !IsAuthenticated, UserId=Guid.Empty, CompanyId/BranchId=Guid.Empty, and orphan BranchId
        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.M2M,
            TenantId = tid,
            ServicePrincipalId = spid,
            IsAuthenticated = false
        }).Error.Code.Should().Be(MultiPlaneErrors.UnauthenticatedPrincipal.Code);

        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.M2M,
            TenantId = tid,
            ServicePrincipalId = Guid.Empty,
            IsAuthenticated = true
        }).Error.Code.Should().Be(MultiPlaneErrors.M2MContextIncomplete.Code);

        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.M2M,
            TenantId = tid,
            ServicePrincipalId = spid,
            UserId = Guid.Empty,
            IsAuthenticated = true
        }).Error.Code.Should().Be(MultiPlaneErrors.M2MHumanUserProhibited.Code);

        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.M2M,
            TenantId = tid,
            ServicePrincipalId = spid,
            CompanyId = Guid.Empty,
            IsAuthenticated = true
        }).Error.Code.Should().Be(MultiPlaneErrors.EmptyIdentifierProhibited.Code);

        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.M2M,
            TenantId = tid,
            ServicePrincipalId = spid,
            BranchId = Guid.Empty,
            IsAuthenticated = true
        }).Error.Code.Should().Be(MultiPlaneErrors.EmptyIdentifierProhibited.Code);

        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.M2M,
            TenantId = tid,
            ServicePrincipalId = spid,
            CompanyId = null,
            BranchId = bid,
            IsAuthenticated = true
        }).Error.Code.Should().Be(MultiPlaneErrors.OrphanBranchContext.Code);

        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.M2M,
            TenantId = tid,
            ServicePrincipalId = spid,
            CompanyId = cid,
            BranchId = bid,
            IsAuthenticated = true
        }).IsSuccess.Should().BeTrue();

        // MT-ADV-006 & MT-ADV-007: Tenant plane rejects Guid.Empty fields and orphan BranchId without CompanyId
        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.Tenant,
            TenantId = tid,
            CompanyId = null,
            BranchId = bid,
            UserId = uid
        }).Error.Code.Should().Be(MultiPlaneErrors.OrphanBranchContext.Code);

        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.Tenant,
            TenantId = tid,
            CompanyId = cid,
            BranchId = bid,
            UserId = uid
        }).IsSuccess.Should().BeTrue();

        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.Tenant,
            TenantId = tid,
            ServicePrincipalId = Guid.Empty
        }).Error.Code.Should().Be(MultiPlaneErrors.TenantPlaneServicePrincipalProhibited.Code);

        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.Tenant,
            TenantId = tid,
            CompanyId = Guid.Empty
        }).Error.Code.Should().Be(MultiPlaneErrors.EmptyIdentifierProhibited.Code);

        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.Tenant,
            TenantId = tid,
            CompanyId = cid,
            BranchId = Guid.Empty
        }).Error.Code.Should().Be(MultiPlaneErrors.EmptyIdentifierProhibited.Code);

        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.Tenant,
            TenantId = tid,
            UserId = Guid.Empty
        }).Error.Code.Should().Be(MultiPlaneErrors.EmptyIdentifierProhibited.Code);

        // MT-ADV-008: Bootstrap plane rejects BranchId, UserId, and any Guid.Empty
        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.Bootstrap,
            IsBackgroundExecution = true,
            BranchId = bid
        }).Error.Code.Should().Be(MultiPlaneErrors.BootstrapPlaneContaminated.Code);

        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.Bootstrap,
            IsBackgroundExecution = true,
            UserId = uid
        }).Error.Code.Should().Be(MultiPlaneErrors.BootstrapPlaneContaminated.Code);

        MultiPlaneContextValidator.Validate(new StubPlaneContext
        {
            Plane = ExecutionPlane.Bootstrap,
            IsBackgroundExecution = true,
            UserId = Guid.Empty
        }).Error.Code.Should().Be(MultiPlaneErrors.BootstrapPlaneContaminated.Code);
    }

    [Fact]
    public void MT_ADV_009_FeatureFlag_CompleteBranchAndDefaultStructCoverage()
    {
        FeatureFlag defaultFlag = default;
        defaultFlag.IsEmpty.Should().BeTrue();
        defaultFlag.Code.Should().BeEmpty();
        defaultFlag.ToString().Should().BeEmpty();
        defaultFlag.GetHashCode().Should().Be(new FeatureFlag("a") == defaultFlag ? 1 : StringComparer.OrdinalIgnoreCase.GetHashCode(string.Empty));

        Action actNull = () => _ = new FeatureFlag(null!);
        actNull.Should().Throw<ArgumentException>();
        Action actWs = () => _ = new FeatureFlag("   ");
        actWs.Should().Throw<ArgumentException>();

        var f1 = new FeatureFlag("  billing_v2 ");
        var f2 = new FeatureFlag("BILLING_V2");
        var f3 = new FeatureFlag("analytics");

        f1.IsEmpty.Should().BeFalse();
        f1.Code.Should().Be("billing_v2");
        f1.ToString().Should().Be("billing_v2");
        f1.Equals(f2).Should().BeTrue();
        f1.Equals((object?)f2).Should().BeTrue();
        f1.Equals((object?)f3).Should().BeFalse();
        f1.Equals((object?)"billing_v2").Should().BeFalse();
        f1.Equals((object?)null).Should().BeFalse();
        f1.GetHashCode().Should().Be(f2.GetHashCode());
        (f1 == f2).Should().BeTrue();
        (f1 != f3).Should().BeTrue();
    }

    [Fact]
    public void MT_ADV_010_RequiredTenant_ChecksEmptyIdBeforeIsActiveAndRejectsRogueResolvedEmptyId()
    {
        // Empty ID + Inactive must throw TenantNotFoundException BEFORE TenantInactiveException
        ITenantContext emptyInactive = new RogueTenantContext(
            new TenantInfo(TenantId.Empty, "empty-inactive", isActive: false),
            isResolved: false);
        Action actEmptyInactive = () => _ = emptyInactive.RequiredTenant;
        actEmptyInactive.Should().Throw<TenantNotFoundException>();

        // Custom ITenantContext claiming IsResolved = true with TenantId.Empty must still throw TenantNotFoundException
        ITenantContext rogueEmpty = new RogueTenantContext(
            new TenantInfo(TenantId.Empty, "rogue-empty", isActive: true),
            isResolved: true);
        Action actRogueEmpty = () => _ = rogueEmpty.RequiredTenant;
        actRogueEmpty.Should().Throw<TenantNotFoundException>();
    }
}
