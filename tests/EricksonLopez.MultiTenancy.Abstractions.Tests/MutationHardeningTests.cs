// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.Features;
using EricksonLopez.MultiTenancy.Serialization;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public sealed class MutationHardeningTests
{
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

    private static ReadOnlySequence<byte> CreateMultiSegmentUtf8(string json, int chunkSize = 5)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        BufferSegment? first = null;
        BufferSegment? current = null;
        for (var offset = 0; offset < bytes.Length; offset += chunkSize)
        {
            var len = Math.Min(chunkSize, bytes.Length - offset);
            var slice = new ReadOnlyMemory<byte>(bytes, offset, len);
            if (first is null)
            {
                first = current = new BufferSegment(slice);
            }
            else
            {
                current = current!.Append(slice);
            }
        }

        return first is null ? ReadOnlySequence<byte>.Empty : new ReadOnlySequence<byte>(first, 0, current!, current!.Memory.Length);
    }

    private sealed class CustomTenantContextStub : ITenantContext
    {
        public ITenantInfo? Tenant { get; init; }
        public bool IsResolved { get; init; }
        public TenantResolutionSource Source => TenantResolutionSource.ExplicitScope;
    }

    private sealed class CustomMultiPlaneContextStub : IMultiPlaneContext
    {
        public ExecutionPlane Plane { get; init; }
        public TenantId TenantId => TenantId.Empty;
        public Guid? CompanyId => null;
        public Guid? OrganizationUnitId => null;
        public Guid? BranchId => null;
        public Guid? UserId => null;
        public Guid? ServicePrincipalId => null;
        public string? CorrelationId => null;
        public bool IsAuthenticated => false;
        public bool IsBackgroundExecution => false;
        public bool HasTenantContext => false;
        public bool HasCompanyContext => false;
        public bool HasOrganizationUnitContext => false;
    }

    [Fact]
    public void TenantIdJsonConverter_MultiSegmentEscapedWhitespaceAndPropertyNames_KillAllMutants()
    {
        var converter = new TenantIdJsonConverter();
        var options = new JsonSerializerOptions();
        var expectedGuid = Guid.Parse("12345678-1234-1234-1234-123456789abc");
        var expectedTid = new TenantId(expectedGuid);

        // 1. Non-string token message on Read & non-PropertyName token message on ReadAsPropertyName
        ((Action)(() =>
        {
            var r = new Utf8JsonReader("123"u8);
            r.Read();
            converter.Read(ref r, typeof(TenantId), options);
        })).Should().Throw<JsonException>().WithMessage("*Unexpected JSON token 'Number' when parsing TenantId*");

        ((Action)(() =>
        {
            var r = new Utf8JsonReader("\"12345678-1234-1234-1234-123456789abc\""u8);
            r.Read();
            converter.ReadAsPropertyName(ref r, typeof(TenantId), options);
        })).Should().Throw<JsonException>().WithMessage("*Unexpected JSON token 'String' when parsing TenantId property name*");

        // 2. Escaped GUID string (ValueIsEscaped == true, single segment <= 68 bytes & > 68 bytes with whitespace padding)
        var escapedGuidJson = "\"\\u00312345678-1234-1234-1234-123456789abc\"";
        {
            var r = new Utf8JsonReader(Encoding.UTF8.GetBytes(escapedGuidJson));
            r.Read();
            converter.Read(ref r, typeof(TenantId), options).Should().Be(expectedTid);
        }

        // Escaped whitespace <= 68 bytes and > 68 bytes
        {
            var r = new Utf8JsonReader("\"\\u0020\\t\\r\\n\""u8);
            r.Read();
            converter.Read(ref r, typeof(TenantId), options).Should().Be(TenantId.Empty);
        }
        {
            var longWhitespaceJson = $"\"{new string(' ', 80)}\"";
            var r = new Utf8JsonReader(Encoding.UTF8.GetBytes(longWhitespaceJson));
            r.Read();
            converter.Read(ref r, typeof(TenantId), options).Should().Be(TenantId.Empty);
        }
        {
            var longPaddedGuidJson = $"\"{new string(' ', 40)}{expectedGuid:D}{new string(' ', 40)}\"";
            var r = new Utf8JsonReader(Encoding.UTF8.GetBytes(longPaddedGuidJson));
            r.Read();
            converter.Read(ref r, typeof(TenantId), options).Should().Be(expectedTid);
        }

        // Unescaped ASCII whitespace variants (' ', '\t' unused in JSON literal unless unescaped space; raw UTF8 space)
        {
            var r = new Utf8JsonReader("\"   \""u8);
            r.Read();
            converter.Read(ref r, typeof(TenantId), options).Should().Be(TenantId.Empty);
        }

        // 3. Multi-segment ReadOnlySequence<byte> (HasValueSequence == true) <= 68 bytes and > 68 bytes for Read & ReadAsPropertyName!
        {
            var seqGuid = CreateMultiSegmentUtf8($"\"{expectedGuid:D}\"", chunkSize: 4);
            var r = new Utf8JsonReader(seqGuid);
            r.Read();
            r.HasValueSequence.Should().BeTrue();
            converter.Read(ref r, typeof(TenantId), options).Should().Be(expectedTid);
        }
        {
            var seqExact68 = CreateMultiSegmentUtf8($"\"{new string(' ', 16)}{expectedGuid:D}{new string(' ', 16)}\"", chunkSize: 7);
            var r = new Utf8JsonReader(seqExact68);
            r.Read();
            converter.Read(ref r, typeof(TenantId), options).Should().Be(expectedTid);
        }
        {
            var seqOver68 = CreateMultiSegmentUtf8($"\"{new string(' ', 40)}{expectedGuid:D}{new string(' ', 40)}\"", chunkSize: 9);
            var r = new Utf8JsonReader(seqOver68);
            r.Read();
            converter.Read(ref r, typeof(TenantId), options).Should().Be(expectedTid);
        }
        {
            var seqOver68Invalid = CreateMultiSegmentUtf8($"\"{new string('z', 80)}\"", chunkSize: 9);
            ((Action)(() =>
            {
                var r = new Utf8JsonReader(seqOver68Invalid);
                r.Read();
                converter.Read(ref r, typeof(TenantId), options);
            })).Should().Throw<JsonException>().WithMessage("*Unable to parse*");
        }

        // 4. ReadAsPropertyName: fast path, trailing junk after GUID (bytesConsumed != ValueSpan.Length), empty GUID, escaped GUID, multi-segment <= 68 and > 68
        ((Action)(() =>
        {
            var r = new Utf8JsonReader("{\"00000000-0000-0000-0000-000000000000\":1}"u8);
            r.Read();
            r.Read();
            converter.ReadAsPropertyName(ref r, typeof(TenantId), options);
        })).Should().Throw<JsonException>().WithMessage("*Unable to parse empty GUID as a valid TenantId property name*");

        ((Action)(() =>
        {
            var r = new Utf8JsonReader("{\"12345678-1234-1234-1234-123456789abc-TRAILING\":1}"u8);
            r.Read();
            r.Read();
            converter.ReadAsPropertyName(ref r, typeof(TenantId), options);
        })).Should().Throw<JsonException>().WithMessage("*Unable to parse*as a valid TenantId property name*");

        {
            var r = new Utf8JsonReader(Encoding.UTF8.GetBytes($"{{\"\\u00312345678-1234-1234-1234-123456789abc\":1}}"));
            r.Read();
            r.Read();
            converter.ReadAsPropertyName(ref r, typeof(TenantId), options).Should().Be(expectedTid);
        }
        {
            var seqProp = CreateMultiSegmentUtf8($"{{\"{expectedGuid:N}\":1}}", chunkSize: 4);
            var r = new Utf8JsonReader(seqProp);
            r.Read();
            r.Read();
            r.HasValueSequence.Should().BeTrue();
            converter.ReadAsPropertyName(ref r, typeof(TenantId), options).Should().Be(expectedTid);
        }
        ((Action)(() =>
        {
            var seqPropLongBad = CreateMultiSegmentUtf8($"{{\"{new string('x', 75)}\":1}}", chunkSize: 8);
            var r = new Utf8JsonReader(seqPropLongBad);
            r.Read();
            r.Read();
            converter.ReadAsPropertyName(ref r, typeof(TenantId), options);
        })).Should().Throw<JsonException>().WithMessage("*as a valid TenantId property name*");

        // 5. Exact 68-byte stackalloc zero-allocation boundary (single-segment & multi-segment for both Read and ReadAsPropertyName)
        var exact68Utf8 = Encoding.UTF8.GetBytes($"\"{new string(' ', 16)}{expectedGuid:D}{new string(' ', 16)}\"");
        var exact68PropUtf8 = Encoding.UTF8.GetBytes($"{{\"{new string(' ', 16)}{expectedGuid:D}{new string(' ', 16)}\":1}}");
        var seqExact68Read = CreateMultiSegmentUtf8($"\"{new string(' ', 16)}{expectedGuid:D}{new string(' ', 16)}\"", chunkSize: 9);
        var seqExact68Prop = CreateMultiSegmentUtf8($"{{\"{new string(' ', 16)}{expectedGuid:D}{new string(' ', 16)}\":1}}", chunkSize: 9);

        // Warmup JIT
        {
            var rw = new Utf8JsonReader(exact68Utf8);
            rw.Read();
            _ = converter.Read(ref rw, typeof(TenantId), options);
            var rpw = new Utf8JsonReader(exact68PropUtf8);
            rpw.Read();
            rpw.Read();
            _ = converter.ReadAsPropertyName(ref rpw, typeof(TenantId), options);
        }

        var allocBefore = GC.GetAllocatedBytesForCurrentThread();
        {
            var r1 = new Utf8JsonReader(exact68Utf8);
            r1.Read();
            var v1 = converter.Read(ref r1, typeof(TenantId), options);

            var r2 = new Utf8JsonReader(seqExact68Read);
            r2.Read();
            var v2 = converter.Read(ref r2, typeof(TenantId), options);

            var r3 = new Utf8JsonReader(exact68PropUtf8);
            r3.Read();
            r3.Read();
            var v3 = converter.ReadAsPropertyName(ref r3, typeof(TenantId), options);

            var r4 = new Utf8JsonReader(seqExact68Prop);
            r4.Read();
            r4.Read();
            var v4 = converter.ReadAsPropertyName(ref r4, typeof(TenantId), options);

            var allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            allocDelta.Should().Be(0, "68-byte inputs must execute entirely on the stackalloc fast path with 0 heap bytes allocated");
            v1.Should().Be(expectedTid);
            v2.Should().Be(expectedTid);
            v3.Should().Be(expectedTid);
            v4.Should().Be(expectedTid);
        }

        // Multi-segment whitespace ReadAsPropertyName fails closed
        ((Action)(() =>
        {
            var seqBlankProp = CreateMultiSegmentUtf8("{\"      \":1}", chunkSize: 3);
            var r = new Utf8JsonReader(seqBlankProp);
            r.Read();
            r.Read();
            converter.ReadAsPropertyName(ref r, typeof(TenantId), options);
        })).Should().Throw<JsonException>().WithMessage("*as a valid TenantId property name*");
    }

    private sealed record DerivedPrintTenantInfo(TenantId Id, string Name) : TenantInfo(Id, Name)
    {
        public bool InvokePrintMembers(StringBuilder sb) => PrintMembers(sb);
    }

    [Fact]
    public void TenantInfo_TenantErrors_TypeConverter_And_DomainPrimitives_KillAllMutants()
    {
        var tid = new TenantId(Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"));

        // 1. TenantInfo.ToString() / PrintMembers exact output, null guard, and return true
        var derived = new DerivedPrintTenantInfo(tid, "SubCorp");
        ((Action)(() => derived.InvokePrintMembers(null!))).Should().Throw<ArgumentNullException>();
        derived.InvokePrintMembers(new StringBuilder()).Should().BeTrue();

        var activeWithConn = new TenantInfo(tid, "AcmeCorp", isActive: true, connectionString: "Server=secret;Password=123");
        var s1 = activeWithConn.ToString();
        s1.Should().Contain($"Id = {tid}");
        s1.Should().Contain(", Name = AcmeCorp");
        s1.Should().Contain(", ConnectionString = [REDACTED]");
        s1.Should().Contain(", IsActive = True");
        s1.Should().Contain(", Properties = ");
        s1.Should().NotContain("Password=123");

        var inactiveNoConn = new TenantInfo(tid, "OldCorp", isActive: false, connectionString: null);
        var s2 = inactiveNoConn.ToString();
        s2.Should().Contain(", ConnectionString = , IsActive = False");

        // 2. TenantErrors.InvalidId sanitization boundaries: null/empty, exact length 64, length 65, control chars without truncation, control chars with truncation
        TenantErrors.InvalidId(null).Description.Should().Be("'' is not a valid tenant identifier.");
        TenantErrors.InvalidId(string.Empty).Description.Should().Be("'' is not a valid tenant identifier.");

        var exact64 = new string('a', 64);
        TenantErrors.InvalidId(exact64).Description.Should().Be($"'{exact64}' is not a valid tenant identifier.");

        var len65 = new string('b', 65);
        TenantErrors.InvalidId(len65).Description.Should().Be($"'{new string('b', 61)}...' is not a valid tenant identifier.");

        TenantErrors.InvalidId("ab\ncd\0ef").Description.Should().Be("'ab?cd?ef' is not a valid tenant identifier.");
        ((Action)(() => TenantId.Create("ab\rcd".AsSpan())))
            .Should().Throw<ArgumentException>().WithMessage("*'ab?cd' is not a valid tenant identifier*");

        var controlAndTrunc = "x\ny" + new string('z', 70);
        var expectedCtrlTrunc = "x?y" + new string('z', 58) + "...";
        TenantErrors.InvalidId(controlAndTrunc).Description.Should().Be($"'{expectedCtrlTrunc}' is not a valid tenant identifier.");

        // 3. TenantIdTypeConverter exact conversion, null destinationType guard, & failure message
        var tc = TypeDescriptor.GetConverter(typeof(TenantId));
        ((Action)(() => tc.ConvertTo(null, null, tid, null!))).Should().Throw<ArgumentNullException>();
        tc.ConvertFrom(null, null, tid.ToString()).Should().Be(tid);
        tc.ConvertFrom(null, null, tid.Value).Should().Be(tid);
        tc.ConvertTo(null, null, tid, typeof(string)).Should().Be(tid.ToString());
        tc.ConvertTo(null, null, tid, typeof(Guid)).Should().Be(tid.Value);
        ((Action)(() => tc.ConvertFrom(null, null, "not-a-guid")))
            .Should().Throw<FormatException>().WithMessage("*'not-a-guid' is not a valid non-empty tenant identifier*");

        // 4. FeatureFlag validation message, ITenantContext RequiredTenant empty ID & unresolved messages, ExecutionPlaneExtensions, MultiPlaneContextValidator messages
        default(FeatureFlag).Code.Should().BeEmpty();
        ((Action)(() => _ = new FeatureFlag("  "))).Should().Throw<ArgumentException>().WithMessage("*Feature flag code cannot be null or whitespace*");

        var emptyIdCtx = new CustomTenantContextStub
        {
            Tenant = new TenantInfo(TenantId.Empty, "Empty", isActive: true),
            IsResolved = false
        };
        ((Action)(() => _ = ((ITenantContext)emptyIdCtx).RequiredTenant))
            .Should().Throw<TenantNotFoundException>().WithMessage("The resolved tenant is invalid or has an empty identifier.");

        var unresolvedWithActiveTenant = new CustomTenantContextStub
        {
            Tenant = new TenantInfo(tid, "Acme", isActive: true),
            IsResolved = false
        };
        ((Action)(() => _ = ((ITenantContext)unresolvedWithActiveTenant).RequiredTenant))
            .Should().Throw<TenantNotFoundException>().WithMessage("The resolved tenant is invalid or has an empty identifier.");

        ((Action)(() => _ = ((ExecutionPlane)99).ToWireCode()))
            .Should().Throw<ArgumentOutOfRangeException>().WithMessage("*Unsupported execution plane*");

        var invalidPlaneCtx = new CustomMultiPlaneContextStub { Plane = (ExecutionPlane)99 };
        ((Action)(() => MultiPlaneContextValidator.Validate(invalidPlaneCtx)))
            .Should().Throw<ArgumentOutOfRangeException>().WithMessage("*Unsupported execution plane value*");
    }
}
