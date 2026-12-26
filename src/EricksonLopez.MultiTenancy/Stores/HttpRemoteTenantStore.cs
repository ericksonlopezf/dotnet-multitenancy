// Copyright © Erickson Lopez. MIT License.
using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;
using Microsoft.Extensions.Options;

namespace EricksonLopez.MultiTenancy.Stores;

/// <summary>
/// Provides a tenant store that queries a remote HTTP endpoint for tenant metadata.
/// </summary>
/// <typeparam name="TTenant">The concrete tenant metadata type.</typeparam>
public sealed class HttpRemoteTenantStore<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties)] TTenant>
    : ITenantLookupStore<TTenant>
    where TTenant : class, ITenantInfo
{
    private const int _maxIdentifierLength = 256;
    private static readonly JsonSerializerOptions _defaultJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private readonly HttpRemoteTenantStoreOptions _options;
    private readonly JsonTypeInfo<TTenant>? _jsonTypeInfo;

    /// <summary>
    /// Initializes a new instance of the <see cref="HttpRemoteTenantStore{TTenant}"/> class.
    /// </summary>
    /// <param name="httpClient">The HTTP client used to perform remote requests.</param>
    /// <param name="options">The remote store configuration options.</param>
    /// <exception cref="ArgumentNullException"><paramref name="httpClient"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The configured <see cref="HttpRemoteTenantStoreOptions.BaseAddress"/> or <see cref="HttpClient.BaseAddress"/>
    /// is not an absolute URI or violates the transport security policy (<see cref="HttpRemoteTenantStoreOptions.RequireHttps"/>).
    /// </exception>
    public HttpRemoteTenantStore(HttpClient httpClient, IOptions<HttpRemoteTenantStoreOptions> options)
        : this(httpClient, options, jsonTypeInfo: null, isSharedDefaultClient: false)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="HttpRemoteTenantStore{TTenant}"/> class with Native AOT metadata support.
    /// </summary>
    /// <param name="httpClient">The HTTP client used to perform remote requests.</param>
    /// <param name="options">The remote store configuration options.</param>
    /// <param name="jsonTypeInfo">The source-generated JSON metadata for Native AOT environments.</param>
    /// <exception cref="ArgumentNullException"><paramref name="httpClient"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The configured <see cref="HttpRemoteTenantStoreOptions.BaseAddress"/> or <see cref="HttpClient.BaseAddress"/>
    /// is not an absolute URI or violates the transport security policy (<see cref="HttpRemoteTenantStoreOptions.RequireHttps"/>).
    /// </exception>
    public HttpRemoteTenantStore(
        HttpClient httpClient,
        IOptions<HttpRemoteTenantStoreOptions> options,
        JsonTypeInfo<TTenant>? jsonTypeInfo = null)
        : this(httpClient, options, jsonTypeInfo, isSharedDefaultClient: false)
    {
    }

    internal HttpRemoteTenantStore(
        HttpClient httpClient,
        IOptions<HttpRemoteTenantStoreOptions>? options,
        JsonTypeInfo<TTenant>? jsonTypeInfo,
        bool isSharedDefaultClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = options?.Value ?? new HttpRemoteTenantStoreOptions();

        if (jsonTypeInfo is not null)
        {
            _jsonTypeInfo = jsonTypeInfo;
        }
        else if (typeof(TTenant) == typeof(TenantInfo))
        {
            _jsonTypeInfo = (JsonTypeInfo<TTenant>)(object)InternalTenantInfoJsonContext.Default.TenantInfo;
        }

        if (_options.BaseAddress is not null)
        {
            ValidateBaseUri(_options.BaseAddress, _options.RequireHttps, nameof(options));
        }

        if (_httpClient.BaseAddress is not null)
        {
            ValidateBaseUri(_httpClient.BaseAddress, _options.RequireHttps, nameof(httpClient));
        }

        if (!isSharedDefaultClient && _options.BaseAddress is not null && _httpClient.BaseAddress is null)
        {
            _httpClient.BaseAddress = _options.BaseAddress;
        }
    }

    /// <inheritdoc />
    [UnconditionalSuppressMessage("Trimming", "IL2026:RequiresUnreferencedCode", Justification = "TenantInfo uses source-generated InternalTenantInfoJsonContext; custom TTenant types preserve members via DynamicallyAccessedMembers or supply JsonTypeInfo<TTenant>.")]
    [UnconditionalSuppressMessage("AOT", "IL3050:RequiresDynamicCode", Justification = "TenantInfo uses source-generated InternalTenantInfoJsonContext; custom TTenant callers under Native AOT supply JsonTypeInfo<TTenant>.")]
    public async Task<Result<TTenant>> GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken = default)
    {
        if (tenantId.IsEmpty)
        {
            return Result<TTenant>.Failure(TenantErrors.InvalidId("Empty"));
        }

        var endpoint = string.Format(CultureInfo.InvariantCulture, _options.EndpointTemplate, tenantId.Value);
        if (!TryBuildRequestUri(endpoint, out var requestUri, out var schemeError))
        {
            return Result<TTenant>.Failure(schemeError!);
        }

        using var timeoutCts = CreateTimeoutTokenSource(cancellationToken);
        var effectiveToken = timeoutCts?.Token ?? cancellationToken;

        try
        {
            using var response = await _httpClient.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, effectiveToken).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return Result<TTenant>.Failure(TenantErrors.NotFound(tenantId));
            }

            if (!response.IsSuccessStatusCode)
            {
                return Result<TTenant>.Failure(Error.Failure(
                    "RemoteStore.HttpError",
                    $"Remote tenant store returned HTTP status {(int)response.StatusCode} ({response.ReasonPhrase})."));
            }

            var tenant = _jsonTypeInfo is not null
                ? await response.Content.ReadFromJsonAsync(_jsonTypeInfo, effectiveToken).ConfigureAwait(false)
                : await response.Content.ReadFromJsonAsync<TTenant>(_defaultJsonOptions, effectiveToken).ConfigureAwait(false);
            if (tenant is null)
            {
                return Result<TTenant>.Failure(TenantErrors.NotFound(tenantId));
            }

            if (tenant.Id.IsEmpty || tenant.Id != tenantId)
            {
                return Result<TTenant>.Failure(Error.Failure(
                    "RemoteStore.IdentityMismatch",
                    $"Remote tenant store returned mismatched or empty TenantId for requested tenant '{tenantId}'."));
            }

            return Result<TTenant>.Success(tenant);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result<TTenant>.Failure(Error.Failure(
                "RemoteStore.Unavailable",
                $"Failed to communicate with remote tenant store: {ex.Message}"));
        }
    }

    /// <inheritdoc />
    async Task<Result<ITenantInfo>> ITenantStore.GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        var result = await GetTenantAsync(tenantId, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? Result<ITenantInfo>.Success(result.Value)
            : Result<ITenantInfo>.Failure(result.Error);
    }

    /// <inheritdoc />
    [UnconditionalSuppressMessage("Trimming", "IL2026:RequiresUnreferencedCode", Justification = "TenantInfo uses source-generated InternalTenantInfoJsonContext; custom TTenant types preserve members via DynamicallyAccessedMembers or supply JsonTypeInfo<TTenant>.")]
    [UnconditionalSuppressMessage("AOT", "IL3050:RequiresDynamicCode", Justification = "TenantInfo uses source-generated InternalTenantInfoJsonContext; custom TTenant callers under Native AOT supply JsonTypeInfo<TTenant>.")]
    public async Task<Result<TTenant>> GetTenantByIdentifierAsync(string identifier, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            return Result<TTenant>.Failure(TenantErrors.InvalidId(identifier ?? "null"));
        }

        var trimmed = identifier.Trim();
        if (ContainsProhibitedPathCharacters(trimmed))
        {
            return Result<TTenant>.Failure(TenantErrors.InvalidId(identifier));
        }

        var endpoint = string.Format(CultureInfo.InvariantCulture, _options.IdentifierEndpointTemplate, Uri.EscapeDataString(trimmed));
        if (!TryBuildRequestUri(endpoint, out var requestUri, out var schemeError))
        {
            return Result<TTenant>.Failure(schemeError!);
        }

        using var timeoutCts = CreateTimeoutTokenSource(cancellationToken);
        var effectiveToken = timeoutCts?.Token ?? cancellationToken;

        try
        {
            using var response = await _httpClient.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, effectiveToken).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return Result<TTenant>.Failure(Error.NotFound(
                    "Tenant.NotFound",
                    $"Tenant with identifier '{trimmed}' was not found in remote store."));
            }

            if (!response.IsSuccessStatusCode)
            {
                return Result<TTenant>.Failure(Error.Failure(
                    "RemoteStore.HttpError",
                    $"Remote tenant store returned HTTP status {(int)response.StatusCode} ({response.ReasonPhrase})."));
            }

            var tenant = _jsonTypeInfo is not null
                ? await response.Content.ReadFromJsonAsync(_jsonTypeInfo, effectiveToken).ConfigureAwait(false)
                : await response.Content.ReadFromJsonAsync<TTenant>(_defaultJsonOptions, effectiveToken).ConfigureAwait(false);
            if (tenant is null)
            {
                return Result<TTenant>.Failure(Error.NotFound(
                    "Tenant.NotFound",
                    $"Tenant with identifier '{trimmed}' was not found in remote store."));
            }

            if (tenant.Id.IsEmpty || !MatchesRequestedIdentifier(tenant, trimmed))
            {
                return Result<TTenant>.Failure(Error.Failure(
                    "RemoteStore.IdentityMismatch",
                    $"Remote tenant store returned mismatched or empty tenant identity for requested identifier '{trimmed}'."));
            }

            return Result<TTenant>.Success(tenant);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result<TTenant>.Failure(Error.Failure(
                "RemoteStore.Unavailable",
                $"Failed to communicate with remote tenant store: {ex.Message}"));
        }
    }

    /// <inheritdoc />
    async Task<Result<ITenantInfo>> ITenantLookupStore.GetTenantByIdentifierAsync(string identifier, CancellationToken cancellationToken)
    {
        var result = await GetTenantByIdentifierAsync(identifier, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? Result<ITenantInfo>.Success(result.Value)
            : Result<ITenantInfo>.Failure(result.Error);
    }

    private CancellationTokenSource? CreateTimeoutTokenSource(CancellationToken cancellationToken)
    {
        if (_options.Timeout <= TimeSpan.Zero || _options.Timeout == Timeout.InfiniteTimeSpan)
        {
            return null;
        }

        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(_options.Timeout);
        return cts;
    }

    private bool TryBuildRequestUri(string endpoint, out Uri requestUri, out Error? error)
    {
        if (endpoint.StartsWith("//", StringComparison.Ordinal))
        {
            requestUri = null!;
            error = Error.Failure("RemoteStore.InsecureTransport", "Protocol-relative remote tenant store endpoints are prohibited.");
            return false;
        }

        var baseAddress = _httpClient.BaseAddress ?? _options.BaseAddress;
        var isRootRelativePath = endpoint.StartsWith('/');
        if (!isRootRelativePath && Uri.TryCreate(endpoint, UriKind.Absolute, out var absoluteUri))
        {
            if (!IsAllowedScheme(absoluteUri, _options.RequireHttps))
            {
                requestUri = null!;
                error = Error.Failure("RemoteStore.InsecureTransport", "Remote tenant store endpoint must use HTTPS.");
                return false;
            }

            requestUri = absoluteUri;
            error = null;
            return true;
        }

        if (baseAddress is not null)
        {
            if (!IsAllowedScheme(baseAddress, _options.RequireHttps))
            {
                requestUri = null!;
                error = Error.Failure("RemoteStore.InsecureTransport", "Remote tenant store base address must use HTTPS.");
                return false;
            }

            requestUri = _httpClient.BaseAddress is null
                ? new Uri(baseAddress, endpoint)
                : new Uri(endpoint, UriKind.Relative);
            error = null;
            return true;
        }

        requestUri = new Uri(endpoint, UriKind.RelativeOrAbsolute);
        error = null;
        return true;
    }

    private static void ValidateBaseUri(Uri uri, bool requireHttps, string paramName)
    {
        if (!uri.IsAbsoluteUri)
        {
            throw new ArgumentException("BaseAddress must be an absolute URI.", paramName);
        }

        if (!IsAllowedScheme(uri, requireHttps))
        {
            throw new ArgumentException(
                "Remote tenant store BaseAddress must use HTTPS (or loopback HTTP during local development unless RequireHttps is false).",
                paramName);
        }
    }

    private static bool IsAllowedScheme(Uri uri, bool requireHttps)
    {
        if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            return !requireHttps || uri.IsLoopback;
        }

        return false;
    }

    private static bool ContainsProhibitedPathCharacters(string value)
    {
        if (value is "." or ".." || value.Length > _maxIdentifierLength)
        {
            return true;
        }

        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c is '/' or '\\' or '?' or '#' or '%' || char.IsControl(c))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesRequestedIdentifier(TTenant tenant, string trimmedIdentifier)
    {
        if (TenantId.TryCreate(trimmedIdentifier, out var requestedId))
        {
            return tenant.Id == requestedId;
        }

        return string.Equals(tenant.Name, trimmedIdentifier, StringComparison.OrdinalIgnoreCase);
    }
}
