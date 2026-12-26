// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;

namespace EricksonLopez.MultiTenancy.Features;

/// <summary>
/// Evaluates tenant- and company-scoped <see cref="FeatureFlag"/> entitlements using fail-closed semantics.
/// </summary>
public interface IFeatureGate
{
    /// <summary>
    /// Determines whether <paramref name="feature"/> is enabled for the ambient tenant or company scope.
    /// </summary>
    /// <param name="feature">The feature flag to evaluate.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests during the asynchronous operation.</param>
    /// <returns>
    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous (or synchronously completed) operation.
    /// The result is <see langword="true"/> when <paramref name="feature"/> is enabled; otherwise, <see langword="false"/>.
    /// </returns>
    ValueTask<bool> IsEnabledAsync(FeatureFlag feature, CancellationToken cancellationToken = default);

    /// <summary>
    /// Verifies that <paramref name="feature"/> is enabled for the ambient tenant or company scope, returning a failure <see cref="EricksonLopez.Result.Result"/> when disabled.
    /// </summary>
    /// <param name="feature">The feature flag to enforce.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests during the asynchronous operation.</param>
    /// <returns>
    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous (or synchronously completed) operation.
    /// The result contains a successful <see cref="EricksonLopez.Result.Result"/> when enabled, or a failure <see cref="EricksonLopez.Result.Result"/> when disabled.
    /// </returns>
    ValueTask<Result.Result> EnsureEnabledAsync(FeatureFlag feature, CancellationToken cancellationToken = default);
}
