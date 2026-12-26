// Copyright © Erickson Lopez. MIT License.
using System;
using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Http;

namespace EricksonLopez.MultiTenancy.AspNetCore.Strategies;

/// <summary>
/// Resolves the tenant identifier from an HTTP request header authenticated by a shared gateway secret.
/// </summary>
public sealed class InternalGatewayHeaderTenantResolutionStrategy : ITenantResolutionStrategy
{
    private const int _maxSecretHeaderLength = 4096;

    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly byte[] _expectedSecretSha256;
    private readonly string _headerName;
    private readonly string _secretHeaderName;

    /// <inheritdoc />
    public string StrategyName => "InternalGatewayHeader";

    /// <inheritdoc />
    public TenantResolutionSource Source => TenantResolutionSource.Header;

    /// <summary>
    /// Initializes a new instance of the <see cref="InternalGatewayHeaderTenantResolutionStrategy"/> class.
    /// </summary>
    /// <param name="httpContextAccessor">The HTTP context accessor.</param>
    /// <param name="expectedSharedSecret">The expected shared secret from the trusted reverse proxy / API gateway.</param>
    /// <param name="headerName">The header name used to extract the tenant identifier (default: <c>X-Tenant-ID</c>).</param>
    /// <param name="secretHeaderName">The header name containing the shared gateway secret (default: <c>X-Gateway-Secret</c>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="httpContextAccessor"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="expectedSharedSecret"/> is <see langword="null"/> or whitespace.</exception>
    public InternalGatewayHeaderTenantResolutionStrategy(
        IHttpContextAccessor httpContextAccessor,
        string expectedSharedSecret,
        string headerName = "X-Tenant-ID",
        string secretHeaderName = "X-Gateway-Secret")
    {
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        if (string.IsNullOrWhiteSpace(expectedSharedSecret))
        {
            throw new ArgumentException("Expected shared secret cannot be null or whitespace.", nameof(expectedSharedSecret));
        }

        var secretByteCount = Encoding.UTF8.GetByteCount(expectedSharedSecret);
        var secretBytes = new byte[secretByteCount];
        try
        {
            Encoding.UTF8.GetBytes(expectedSharedSecret, secretBytes);
            _expectedSecretSha256 = SHA256.HashData(secretBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secretBytes);
        }

        _headerName = string.IsNullOrWhiteSpace(headerName) ? "X-Tenant-ID" : headerName;
        _secretHeaderName = string.IsNullOrWhiteSpace(secretHeaderName) ? "X-Gateway-Secret" : secretHeaderName;
    }

    /// <inheritdoc />
    public ValueTask<Result<TenantId>> ResolveTenantIdAsync(CancellationToken cancellationToken = default)
    {
        var context = _httpContextAccessor.HttpContext;
        if (context is null)
        {
            return ValueTask.FromResult(Result<TenantId>.Failure(TenantErrors.StrategyFailed(StrategyName, "HttpContext is unavailable.")));
        }

        if (!context.Request.Headers.TryGetValue(_secretHeaderName, out var secretValues) || secretValues.Count != 1)
        {
            return ValueTask.FromResult(Result<TenantId>.Failure(TenantErrors.StrategyFailed(StrategyName, $"Gateway secret header '{_secretHeaderName}' is missing or invalid.")));
        }

        var secretStr = secretValues[0];
        if (string.IsNullOrEmpty(secretStr) || secretStr.Length > _maxSecretHeaderLength)
        {
            return ValueTask.FromResult(Result<TenantId>.Failure(TenantErrors.StrategyFailed(StrategyName, $"Gateway secret header '{_secretHeaderName}' is missing or invalid.")));
        }

        var maxByteCount = Encoding.UTF8.GetMaxByteCount(secretStr.Length);
        byte[]? rented = null;
        Span<byte> providedBytes = maxByteCount <= 128
            ? stackalloc byte[128]
            : (rented = ArrayPool<byte>.Shared.Rent(maxByteCount));
        Span<byte> providedHash = stackalloc byte[SHA256.HashSizeInBytes];

        try
        {
            var actualByteCount = Encoding.UTF8.GetBytes(secretStr.AsSpan(), providedBytes);
            var providedSpan = providedBytes[..actualByteCount];
            SHA256.HashData(providedSpan, providedHash);

            if (!CryptographicOperations.FixedTimeEquals(providedHash, _expectedSecretSha256))
            {
                return ValueTask.FromResult(Result<TenantId>.Failure(TenantErrors.StrategyFailed(StrategyName, $"Gateway secret header '{_secretHeaderName}' is missing or invalid.")));
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(providedHash);
            if (rented is not null)
            {
                CryptographicOperations.ZeroMemory(rented);
                ArrayPool<byte>.Shared.Return(rented);
            }
            else
            {
                CryptographicOperations.ZeroMemory(providedBytes);
            }
        }

        if (context.Request.Headers.TryGetValue(_headerName, out var values) && values.Count > 0)
        {
            if (values.Count != 1)
            {
                return ValueTask.FromResult(Result<TenantId>.Failure(TenantErrors.InvalidId("Multiple tenant header values are not permitted.")));
            }

            var headerValue = values[0];
            if (TenantId.TryCreate(headerValue.AsSpan(), out var tenantId))
            {
                return ValueTask.FromResult(Result<TenantId>.Success(tenantId));
            }

            return ValueTask.FromResult(Result<TenantId>.Failure(TenantErrors.InvalidId(headerValue)));
        }

        return ValueTask.FromResult(Result<TenantId>.Failure(TenantErrors.StrategyFailed(StrategyName, $"Header '{_headerName}' is missing.")));
    }
}
