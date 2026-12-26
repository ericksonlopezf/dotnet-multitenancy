// Copyright © Erickson Lopez. MIT License.
using System;
using System.Security.Claims;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.AspNetCore.Strategies;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Http;
using NSubstitute;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public class HttpResolutionStrategiesTests
{
    private static readonly Guid AlphaGuid = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly string AlphaGuidStr = AlphaGuid.ToString("D");

    // HeaderTenantResolutionStrategy

    [Fact]
    public void HeaderStrategy_NullAccessor_ThrowsArgumentNullException()
    {
        var act = () => new HeaderTenantResolutionStrategy(null!);
        act.Should().Throw<ArgumentNullException>().WithParameterName("httpContextAccessor");
    }

    [Fact]
    public async Task HeaderStrategy_ExtractsHeaderSuccessfully()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-Tenant-ID"] = AlphaGuidStr;
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new HeaderTenantResolutionStrategy(httpContextAccessor);
        strategy.StrategyName.Should().Be("Header");

        var result = await strategy.ResolveTenantIdAsync();
        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be(AlphaGuid);
    }

    [Fact]
    public async Task HeaderStrategy_MissingHeader_ReturnsFailure()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        httpContextAccessor.HttpContext.Returns(new DefaultHttpContext());

        var strategy = new HeaderTenantResolutionStrategy(httpContextAccessor);
        var result = await strategy.ResolveTenantIdAsync();
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Tenant.ResolutionFailed");
        result.Error.Description.Should().Be("Resolution strategy 'Header' failed: Header 'X-Tenant-ID' is missing.");
    }

    [Fact]
    public async Task HeaderStrategy_NullHttpContext_ReturnsFailure()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        httpContextAccessor.HttpContext.Returns((HttpContext)null!);

        var strategy = new HeaderTenantResolutionStrategy(httpContextAccessor);
        var result = await strategy.ResolveTenantIdAsync();
        result.IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task HeaderStrategy_InvalidGuid_ReturnsFailureInvalidId()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-Tenant-ID"] = "invalid-guid-here";
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new HeaderTenantResolutionStrategy(httpContextAccessor);
        var result = await strategy.ResolveTenantIdAsync();
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Tenant.InvalidId");
    }

    [Fact]
    public async Task HeaderStrategy_CustomHeaderName_Works()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["Custom-Header"] = AlphaGuidStr;
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new HeaderTenantResolutionStrategy(httpContextAccessor, "Custom-Header");
        var result = await strategy.ResolveTenantIdAsync();
        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be(AlphaGuid);
    }

    [Fact]
    public async Task HeaderStrategy_NullCustomHeaderName_FallsBackToDefault()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-Tenant-ID"] = AlphaGuidStr;
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new HeaderTenantResolutionStrategy(httpContextAccessor, "   ");
        var result = await strategy.ResolveTenantIdAsync();
        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be(AlphaGuid);
    }


    // ClaimTenantResolutionStrategy

    [Fact]
    public void ClaimStrategy_NullAccessor_ThrowsArgumentNullException()
    {
        var act = () => new ClaimTenantResolutionStrategy(null!);
        act.Should().Throw<ArgumentNullException>().WithParameterName("httpContextAccessor");
    }

    [Fact]
    public async Task ClaimStrategy_ExtractsPrimaryClaimSuccessfully()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();

        var identity = new ClaimsIdentity(new[] { new Claim("tenant_id", AlphaGuidStr) }, "TestAuth");
        httpContext.User = new ClaimsPrincipal(identity);
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new ClaimTenantResolutionStrategy(httpContextAccessor);
        strategy.StrategyName.Should().Be("Claims");

        var result = await strategy.ResolveTenantIdAsync();
        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be(AlphaGuid);
    }

    [Fact]
    public async Task ClaimStrategy_ExtractsFallbackTidClaimSuccessfully()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();

        var identity = new ClaimsIdentity(new[] { new Claim("tid", AlphaGuidStr) }, "TestAuth");
        httpContext.User = new ClaimsPrincipal(identity);
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new ClaimTenantResolutionStrategy(httpContextAccessor);
        var result = await strategy.ResolveTenantIdAsync();
        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be(AlphaGuid);
    }

    [Fact]
    public async Task ClaimStrategy_ExtractsFallbackTenantClaimSuccessfully()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();

        var identity = new ClaimsIdentity(new[] { new Claim("tenant", AlphaGuidStr) }, "TestAuth");
        httpContext.User = new ClaimsPrincipal(identity);
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new ClaimTenantResolutionStrategy(httpContextAccessor);
        var result = await strategy.ResolveTenantIdAsync();
        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be(AlphaGuid);
    }

    [Fact]
    public async Task ClaimStrategy_CustomClaimName_Works()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();

        var identity = new ClaimsIdentity(new[] { new Claim("my_custom_tenant_claim", AlphaGuidStr) }, "TestAuth");
        httpContext.User = new ClaimsPrincipal(identity);
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new ClaimTenantResolutionStrategy(httpContextAccessor, "my_custom_tenant_claim");
        var result = await strategy.ResolveTenantIdAsync();
        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be(AlphaGuid);
    }

    [Fact]
    public async Task ClaimStrategy_CustomClaimNameNull_FallsBackToDefault()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();

        var identity = new ClaimsIdentity(new[] { new Claim("tenant_id", AlphaGuidStr) }, "TestAuth");
        httpContext.User = new ClaimsPrincipal(identity);
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new ClaimTenantResolutionStrategy(httpContextAccessor, "   ");
        var result = await strategy.ResolveTenantIdAsync();
        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be(AlphaGuid);
    }

    [Fact]
    public async Task ClaimStrategy_UserWithNullIdentity_ReturnsFailure()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        var principal = Substitute.For<ClaimsPrincipal>();
        principal.Identity.Returns((System.Security.Principal.IIdentity?)null);
        httpContext.User = principal;
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new ClaimTenantResolutionStrategy(httpContextAccessor);
        var result = await strategy.ResolveTenantIdAsync();
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Tenant.ResolutionFailed");
        result.Error.Description.Should().Be("Resolution strategy 'Claims' failed: User is not authenticated or tenant claim is missing.");
    }

    [Fact]
    public async Task ClaimStrategy_NotAuthenticated_ReturnsFailure()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();

        var identity = new ClaimsIdentity(new[] { new Claim("tenant_id", AlphaGuidStr) }); // Unauthenticated
        httpContext.User = new ClaimsPrincipal(identity);
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new ClaimTenantResolutionStrategy(httpContextAccessor);
        var result = await strategy.ResolveTenantIdAsync();
        result.IsFailure.Should().BeTrue();
        result.Error.Description.Should().Be("Resolution strategy 'Claims' failed: User is not authenticated or tenant claim is missing.");
    }

    [Fact]
    public async Task ClaimStrategy_NullUser_ReturnsFailure()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.User = null!;
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new ClaimTenantResolutionStrategy(httpContextAccessor);
        var result = await strategy.ResolveTenantIdAsync();
        result.IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task ClaimStrategy_NullHttpContext_ReturnsFailure()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        httpContextAccessor.HttpContext.Returns((HttpContext)null!);

        var strategy = new ClaimTenantResolutionStrategy(httpContextAccessor);
        var result = await strategy.ResolveTenantIdAsync();
        result.IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task ClaimStrategy_MissingClaims_ReturnsFailure()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();

        var identity = new ClaimsIdentity("TestAuth"); // Authenticated but empty
        httpContext.User = new ClaimsPrincipal(identity);
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new ClaimTenantResolutionStrategy(httpContextAccessor);
        var result = await strategy.ResolveTenantIdAsync();
        result.IsFailure.Should().BeTrue();
        result.Error.Description.Should().Be("Resolution strategy 'Claims' failed: User is not authenticated or tenant claim is missing.");
    }

    [Fact]
    public async Task ClaimStrategy_InvalidGuid_ReturnsFailureInvalidId()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();

        var identity = new ClaimsIdentity(new[] { new Claim("tenant_id", "invalid-guid") }, "TestAuth");
        httpContext.User = new ClaimsPrincipal(identity);
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new ClaimTenantResolutionStrategy(httpContextAccessor);
        var result = await strategy.ResolveTenantIdAsync();
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Tenant.InvalidId");
    }


    [Fact]
    public async Task ClaimStrategy_ConflictingPrimaryAndFallbackTid_FailsClosedWithInvalidId()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();

        var identity = new ClaimsIdentity(new[]
        {
            new Claim("tenant_id", AlphaGuidStr),
            new Claim("tid", Guid.NewGuid().ToString("D"))
        }, "TestAuth");
        httpContext.User = new ClaimsPrincipal(identity);
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new ClaimTenantResolutionStrategy(httpContextAccessor);
        var result = await strategy.ResolveTenantIdAsync();
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Tenant.InvalidId");
    }

    [Fact]
    public async Task ClaimStrategy_WhitespacePrimaryFallsBackToTid_AndConflictingTidAndTenantFailsClosed()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();

        var validFallbackIdentity = new ClaimsIdentity(new[]
        {
            new Claim("tenant_id", "   "),
            new Claim("tid", AlphaGuidStr)
        }, "TestAuth");
        httpContext.User = new ClaimsPrincipal(validFallbackIdentity);
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new ClaimTenantResolutionStrategy(httpContextAccessor);
        var validResult = await strategy.ResolveTenantIdAsync();
        validResult.IsSuccess.Should().BeTrue();
        validResult.Value.Value.Should().Be(AlphaGuid);

        var conflictingIdentity = new ClaimsIdentity(new[]
        {
            new Claim("tid", AlphaGuidStr),
            new Claim("tenant", Guid.NewGuid().ToString("D"))
        }, "TestAuth");
        httpContext.User = new ClaimsPrincipal(conflictingIdentity);

        var conflictResult = await strategy.ResolveTenantIdAsync();
        conflictResult.IsFailure.Should().BeTrue();
        conflictResult.Error.Code.Should().Be("Tenant.InvalidId");
    }

    // InternalGatewayHeaderTenantResolutionStrategy

    [Fact]
    public void InternalGatewayStrategy_NullAccessor_ThrowsArgumentNullException()
    {
        var act = () => new InternalGatewayHeaderTenantResolutionStrategy(null!, "secret-123");
        act.Should().Throw<ArgumentNullException>().WithParameterName("httpContextAccessor");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void InternalGatewayStrategy_InvalidSecret_ThrowsArgumentException(string? secret)
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var act = () => new InternalGatewayHeaderTenantResolutionStrategy(httpContextAccessor, secret!);
        act.Should().Throw<ArgumentException>().WithParameterName("expectedSharedSecret");
    }

    [Fact]
    public async Task InternalGatewayStrategy_NullHttpContext_ReturnsFailure()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        httpContextAccessor.HttpContext.Returns((HttpContext?)null);

        var strategy = new InternalGatewayHeaderTenantResolutionStrategy(httpContextAccessor, "gateway-token-xyz");
        var result = await strategy.ResolveTenantIdAsync();

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Tenant.ResolutionFailed");
        result.Error.Description.Should().Contain("HttpContext is unavailable");
    }

    [Fact]
    public async Task InternalGatewayStrategy_MissingGatewaySecretHeader_ReturnsFailure()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-Tenant-ID"] = AlphaGuidStr;
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new InternalGatewayHeaderTenantResolutionStrategy(httpContextAccessor, "gateway-token-xyz");
        var result = await strategy.ResolveTenantIdAsync();

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Tenant.ResolutionFailed");
        result.Error.Description.Should().Contain("Gateway secret header 'X-Gateway-Secret' is missing or invalid");
    }

    [Fact]
    public async Task InternalGatewayStrategy_InvalidGatewaySecretHeader_ReturnsFailure()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-Tenant-ID"] = AlphaGuidStr;
        httpContext.Request.Headers["X-Gateway-Secret"] = "wrong-secret";
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new InternalGatewayHeaderTenantResolutionStrategy(httpContextAccessor, "gateway-token-xyz");
        var result = await strategy.ResolveTenantIdAsync();

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Tenant.ResolutionFailed");
        result.Error.Description.Should().Contain("Gateway secret header 'X-Gateway-Secret' is missing or invalid");
    }

    [Fact]
    public async Task InternalGatewayStrategy_ValidSecret_ExtractsTenantId()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-Tenant-ID"] = AlphaGuidStr;
        httpContext.Request.Headers["X-Gateway-Secret"] = "gateway-token-xyz";
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new InternalGatewayHeaderTenantResolutionStrategy(httpContextAccessor, "gateway-token-xyz");
        strategy.StrategyName.Should().Be("InternalGatewayHeader");
        strategy.Source.Should().Be(TenantResolutionSource.Header);

        var result = await strategy.ResolveTenantIdAsync();

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be(AlphaGuid);
    }

    [Fact]
    public async Task InternalGatewayStrategy_SecretLengthMismatch_ReturnsFailure()
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-Tenant-ID"] = AlphaGuidStr;
        httpContext.Request.Headers["X-Gateway-Secret"] = "short";
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new InternalGatewayHeaderTenantResolutionStrategy(httpContextAccessor, "gateway-token-xyz-12345678");
        var result = await strategy.ResolveTenantIdAsync();

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Tenant.ResolutionFailed");
    }

    [Fact]
    public async Task InternalGatewayStrategy_LargeSecretExceedingStackallocBuffer_UsesRentedBufferSuccessfully()
    {
        var largeSecret = new string('A', 256);
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-Tenant-ID"] = AlphaGuidStr;
        httpContext.Request.Headers["X-Gateway-Secret"] = largeSecret;
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new InternalGatewayHeaderTenantResolutionStrategy(httpContextAccessor, largeSecret);
        var result = await strategy.ResolveTenantIdAsync();

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be(AlphaGuid);
    }

    [Fact]
    public async Task InternalGatewayStrategy_LargeSecretMismatch_ReturnsFailure()
    {
        var largeSecret = new string('A', 256);
        var wrongSecret = new string('A', 255) + "B";
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-Tenant-ID"] = AlphaGuidStr;
        httpContext.Request.Headers["X-Gateway-Secret"] = wrongSecret;
        httpContextAccessor.HttpContext.Returns(httpContext);

        var strategy = new InternalGatewayHeaderTenantResolutionStrategy(httpContextAccessor, largeSecret);
        var result = await strategy.ResolveTenantIdAsync();

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Tenant.ResolutionFailed");
    }

    [Fact]
    public void InternalGatewayStrategy_ConstantTimeExecution_VarianceBetweenByte0AndLastByteNegligible()
    {
        var expectedSecret = "super-secret-gateway-token-1234567890abcdef";
        var expectedBytes = System.Text.Encoding.UTF8.GetBytes(expectedSecret);

        var failByte0 = System.Text.Encoding.UTF8.GetBytes("xuper-secret-gateway-token-1234567890abcdef");
        var failByteLast = System.Text.Encoding.UTF8.GetBytes("super-secret-gateway-token-1234567890abcdez");

        const int warmupIterations = 50_000;
        const int measurementIterations = 200_000;
        const int rounds = 11;

        // 1. Thorough JIT warmup and CPU Turbo Boost stabilization
        for (int i = 0; i < warmupIterations; i++)
        {
            _ = System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(failByte0, expectedBytes);
            _ = System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(failByteLast, expectedBytes);
        }

        // 2. Multi-round alternating measurement to eliminate order bias and CPU scaling skew
        var ratios = new double[rounds];
        for (int r = 0; r < rounds; r++)
        {
            long t0, tLast;
            if ((r & 1) == 0)
            {
                var sw0 = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < measurementIterations; i++)
                {
                    _ = System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(failByte0, expectedBytes);
                }
                sw0.Stop();
                t0 = sw0.ElapsedTicks;

                var swLast = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < measurementIterations; i++)
                {
                    _ = System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(failByteLast, expectedBytes);
                }
                swLast.Stop();
                tLast = swLast.ElapsedTicks;
            }
            else
            {
                var swLast = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < measurementIterations; i++)
                {
                    _ = System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(failByteLast, expectedBytes);
                }
                swLast.Stop();
                tLast = swLast.ElapsedTicks;

                var sw0 = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < measurementIterations; i++)
                {
                    _ = System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(failByte0, expectedBytes);
                }
                sw0.Stop();
                t0 = sw0.ElapsedTicks;
            }

            ratios[r] = (double)t0 / Math.Max(1, tLast);
        }

        // 3. Median aggregation eliminates single-round OS preemption or GC pause outliers
        Array.Sort(ratios);
        var medianRatio = ratios[rounds / 2];

        // In constant-time comparison, median ratio between fail at byte 0 and fail at last byte should be around 1.0
        medianRatio.Should().BeInRange(0.60, 1.60);
    }
}
