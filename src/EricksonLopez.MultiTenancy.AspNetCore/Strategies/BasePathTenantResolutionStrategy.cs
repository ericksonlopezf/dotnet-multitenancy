// Copyright © Erickson Lopez. MIT License.
using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.MultiTenancy.AspNetCore.Strategies;

/// <summary>
/// Resolves the tenant identifier from a URL base path segment.
/// </summary>
public sealed class BasePathTenantResolutionStrategy : ITenantResolutionStrategy
{
    private const string _resolvedTenantItemsKey = "__TenantResolution_ResolvedTenant";

    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IServiceProvider? _serviceProvider;
    private readonly int _segmentIndex;

    /// <inheritdoc />
    public string StrategyName => "BasePath";

    /// <inheritdoc />
    public TenantResolutionSource Source => TenantResolutionSource.Route;

    /// <summary>
    /// Initializes a new instance of the <see cref="BasePathTenantResolutionStrategy"/> class.
    /// </summary>
    /// <param name="httpContextAccessor">The HTTP context accessor.</param>
    /// <param name="serviceProvider">The optional service provider used to resolve the tenant lookup store.</param>
    /// <param name="segmentIndex">The zero-based path segment index containing the tenant identifier.</param>
    /// <exception cref="ArgumentNullException"><paramref name="httpContextAccessor"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="segmentIndex"/> is less than zero.</exception>
    public BasePathTenantResolutionStrategy(
        IHttpContextAccessor httpContextAccessor,
        IServiceProvider? serviceProvider = null,
        int segmentIndex = 0)
    {
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        _serviceProvider = serviceProvider;
        _segmentIndex = segmentIndex >= 0 ? segmentIndex : throw new ArgumentOutOfRangeException(nameof(segmentIndex), "Segment index must be non-negative.");
    }

    /// <inheritdoc />
    [SuppressMessage("Major Code Smell", "S3776:Cognitive Complexity of methods should not be too high", Justification = "Hierarchical fallback resolution logic inherently involves sequential fallback branches.")]
    public ValueTask<Result<TenantId>> ResolveTenantIdAsync(CancellationToken cancellationToken = default)
    {
        var context = _httpContextAccessor.HttpContext;
        if (context is not null)
        {
            var path = context.Request.Path.Value;
            if (!string.IsNullOrWhiteSpace(path) && TryGetPathSegmentSpan(path.AsSpan(), _segmentIndex, out var segmentSpan))
            {
                var lookupStore = context.RequestServices?.GetService<ITenantLookupStore>()
                    ?? _serviceProvider?.GetService<ITenantLookupStore>();
                var tenantStore = context.RequestServices?.GetService<ITenantStore>()
                    ?? _serviceProvider?.GetService<ITenantStore>();

                if (lookupStore is null && tenantStore is ITenantLookupStore storeAsLookup)
                {
                    lookupStore = storeAsLookup;
                }

                if (lookupStore is null && tenantStore is null)
                {
                    if (TenantId.TryCreate(segmentSpan, out var directTenantId))
                    {
                        return ValueTask.FromResult(Result<TenantId>.Success(directTenantId));
                    }

                    return ValueTask.FromResult(Result<TenantId>.Failure(TenantErrors.InvalidId(segmentSpan.ToString())));
                }

                return ResolveWithStoreAsync(context, segmentSpan.ToString(), lookupStore, tenantStore, cancellationToken);
            }
        }

        return ValueTask.FromResult(Result<TenantId>.Failure(TenantErrors.StrategyFailed(StrategyName, $"Base path segment at index {_segmentIndex} is missing or invalid.")));
    }

    private static async ValueTask<Result<TenantId>> ResolveWithStoreAsync(
        HttpContext context,
        string identifier,
        ITenantLookupStore? lookupStore,
        ITenantStore? tenantStore,
        CancellationToken cancellationToken)
    {
        if (lookupStore is not null)
        {
            var result = await lookupStore.GetTenantByIdentifierAsync(identifier, cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                context.Items[_resolvedTenantItemsKey] = result.Value;
                return Result<TenantId>.Success(result.Value.Id);
            }
        }
        else if (tenantStore is not null && TenantId.TryCreate(identifier.AsSpan(), out var tenantId))
        {
            var result = await tenantStore.GetTenantAsync(tenantId, cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                context.Items[_resolvedTenantItemsKey] = result.Value;
                return Result<TenantId>.Success(tenantId);
            }
        }

        return Result<TenantId>.Failure(TenantErrors.InvalidId(identifier));
    }

    private static bool TryGetPathSegmentSpan(ReadOnlySpan<char> span, int targetIndex, out ReadOnlySpan<char> segment)
    {
        segment = default;
        var found = false;
        var currentIndex = 0;

        while (!span.IsEmpty)
        {
            while (!span.IsEmpty && span[0] == '/')
            {
                span = span[1..];
            }

            if (span.IsEmpty)
            {
                break;
            }

            var slashIndex = span.IndexOf('/');
            var currentSegment = slashIndex >= 0 ? span[..slashIndex] : span;

            if (currentSegment.SequenceEqual(".".AsSpan()) || currentSegment.SequenceEqual("..".AsSpan()))
            {
                segment = default;
                return false;
            }

            if (currentIndex == targetIndex)
            {
                segment = currentSegment;
                found = true;
            }

            currentIndex++;
            span = slashIndex >= 0 ? span[(slashIndex + 1)..] : default;
        }

        return found && !segment.IsWhiteSpace();
    }
}
