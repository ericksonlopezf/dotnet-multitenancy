// Copyright © Erickson Lopez. MIT License.
using System;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy.AspNetCore.Options;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace EricksonLopez.MultiTenancy.AspNetCore.Strategies;

/// <summary>
/// Resolves the tenant identifier from the request host by looking up the subdomain in the tenant store.
/// </summary>
public sealed partial class HostNameTenantResolutionStrategy : ITenantResolutionStrategy
{
    private const string _resolvedTenantItemsKey = "__TenantResolution_ResolvedTenant";

    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IServiceProvider _serviceProvider;
    private readonly HostNameTenantResolutionStrategyOptions _options;
    private readonly Microsoft.Extensions.Logging.ILogger<HostNameTenantResolutionStrategy>? _logger;

    /// <inheritdoc />
    public string StrategyName => "HostName";

    /// <inheritdoc />
    public TenantResolutionSource Source => TenantResolutionSource.Host;

    /// <summary>
    /// Initializes a new instance of the <see cref="HostNameTenantResolutionStrategy"/> class.
    /// </summary>
    /// <param name="httpContextAccessor">The HTTP context accessor.</param>
    /// <param name="serviceProvider">The service provider used to resolve the tenant store.</param>
    /// <param name="options">The optional configuration options for hostname-based resolution.</param>
    /// <param name="logger">The optional logger for resolution diagnostic events.</param>
    /// <exception cref="ArgumentNullException"><paramref name="httpContextAccessor"/> or <paramref name="serviceProvider"/> is <see langword="null"/>.</exception>
    public HostNameTenantResolutionStrategy(
        IHttpContextAccessor httpContextAccessor,
        IServiceProvider serviceProvider,
        IOptions<HostNameTenantResolutionStrategyOptions>? options = null,
        Microsoft.Extensions.Logging.ILogger<HostNameTenantResolutionStrategy>? logger = null)
    {
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
        _options = options?.Value ?? new HostNameTenantResolutionStrategyOptions();
        _logger = logger;
    }

    /// <inheritdoc />
    [SuppressMessage("Major Code Smell", "S3776:Cognitive Complexity of methods should not be too high", Justification = "Subdomain parsing and fallback tenant store resolution logic requires nested condition branches.")]
    public async ValueTask<Result<TenantId>> ResolveTenantIdAsync(CancellationToken cancellationToken = default)
    {
        var context = _httpContextAccessor.HttpContext;
        if (context is not null)
        {
            var rawHost = context.Request.Host.Host.TrimEnd('.');
            if (string.IsNullOrWhiteSpace(rawHost)
                || rawHost[0] == '.'
                || rawHost[0] == '['
                || rawHost.Contains("..", StringComparison.Ordinal)
                || IPAddress.TryParse(rawHost, out _))
            {
                return Result<TenantId>.Failure(TenantErrors.StrategyFailed(StrategyName, "Host does not match expected tenant subdomain format or tenant not found."));
            }

            var host = rawHost.ToLowerInvariant();
            var subdomain = ExtractSubdomain(host);
            if (!string.IsNullOrEmpty(subdomain) && !_options.ExcludedSubdomains.Contains(subdomain))
            {
                var lookupStore = context.RequestServices?.GetService<ITenantLookupStore>()
                    ?? _serviceProvider.GetService<ITenantLookupStore>();
                var tenantStore = context.RequestServices?.GetService<ITenantStore>()
                    ?? _serviceProvider.GetService<ITenantStore>();

                if (lookupStore is null && tenantStore is ITenantLookupStore storeAsLookup)
                {
                    lookupStore = storeAsLookup;
                }

                if (lookupStore is null && tenantStore is null)
                {
                    return Result<TenantId>.Failure(TenantErrors.StrategyFailed(StrategyName, "ITenantStore is not registered."));
                }

                if (lookupStore is not null)
                {
                    var result = await lookupStore.GetTenantByIdentifierAsync(subdomain, cancellationToken).ConfigureAwait(false);
                    if (result.IsSuccess)
                    {
                        context.Items[_resolvedTenantItemsKey] = result.Value;
                        return Result<TenantId>.Success(result.Value.Id);
                    }

                    if (result.Error.Code == "Tenant.ResolutionFailed"
                        && tenantStore is not null
                        && TenantId.TryCreate(subdomain.AsSpan(), out var cachedFallbackTid))
                    {
                        var fallbackResult = await tenantStore.GetTenantAsync(cachedFallbackTid, cancellationToken).ConfigureAwait(false);
                        if (fallbackResult.IsSuccess)
                        {
                            context.Items[_resolvedTenantItemsKey] = fallbackResult.Value;
                            return Result<TenantId>.Success(cachedFallbackTid);
                        }
                    }
                }
                else if (tenantStore is not null)
                {
                    if (TenantId.TryCreate(subdomain.AsSpan(), out var tenantId))
                    {
                        var result = await tenantStore.GetTenantAsync(tenantId, cancellationToken).ConfigureAwait(false);
                        if (result.IsSuccess)
                        {
                            context.Items[_resolvedTenantItemsKey] = result.Value;
                            return Result<TenantId>.Success(tenantId);
                        }
                    }
                    else if (_logger is not null)
                    {
                        LogFallbackGuidParsingSkipped(_logger, subdomain);
                    }
                }
            }
        }

        return Result<TenantId>.Failure(TenantErrors.StrategyFailed(StrategyName, "Host does not match expected tenant subdomain format or tenant not found."));
    }

    private string? ExtractSubdomain(string host)
    {
        if (!string.IsNullOrEmpty(_options.ExtractionPattern))
        {
            var match = Regex.Match(
                host,
                _options.ExtractionPattern,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(200));

            if (match.Success)
            {
                var group = match.Groups["tenant"];
                if (group.Success && !string.IsNullOrEmpty(group.Value))
                {
                    return group.Value;
                }
            }
        }

        if (!string.IsNullOrEmpty(_options.BaseDomain))
        {
            var baseDomain = _options.BaseDomain.TrimStart('.').TrimEnd('.');
            if (host.EndsWith(baseDomain, StringComparison.OrdinalIgnoreCase))
            {
                var prefixLength = host.Length - baseDomain.Length;
                if (prefixLength > 1 && host[prefixLength - 1] == '.')
                {
                    var prefix = host[..(prefixLength - 1)];
                    var segments = prefix.Split('.', StringSplitOptions.RemoveEmptyEntries);
                    if (segments.Length > 0)
                    {
                        var targetIndex = segments.Length - 1 - _options.SubdomainIndexFromRight;
                        if (targetIndex >= 0 && targetIndex < segments.Length)
                        {
                            return segments[targetIndex];
                        }
                    }
                }
            }
        }

        var hostSpan = host.AsSpan();
        var firstDot = hostSpan.IndexOf('.');
        if (firstDot > 0)
        {
            var remainder = hostSpan[(firstDot + 1)..];
            var secondDot = remainder.IndexOf('.');
            var isLocalhost = remainder.Equals("localhost".AsSpan(), StringComparison.OrdinalIgnoreCase);
            if (secondDot > 0 || isLocalhost)
            {
                return host[..firstDot];
            }
        }

        return null;
    }

    [Microsoft.Extensions.Logging.LoggerMessage(
        EventId = 1,
        Level = Microsoft.Extensions.Logging.LogLevel.Debug,
        Message = "ITenantStore does not implement ITenantLookupStore. Fallback GUID parsing skipped for non-GUID subdomain '{Subdomain}'.")]
    private static partial void LogFallbackGuidParsingSkipped(Microsoft.Extensions.Logging.ILogger logger, string subdomain);
}
