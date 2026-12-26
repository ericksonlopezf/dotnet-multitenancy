// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Provides access to and deterministic lexical scoping for the active <see cref="IMultiPlaneContext"/>
/// across HTTP requests, background jobs, schedulers, and message queue consumers.
/// </summary>
public interface IMultiPlaneContextAccessor
{
    /// <summary>
    /// Gets the active <see cref="IMultiPlaneContext"/> for the current asynchronous execution flow.
    /// Never returns <see langword="null"/>; returns an empty unauthenticated context when no scope is active.
    /// </summary>
    IMultiPlaneContext Current { get; }

    /// <summary>
    /// Pushes a new <see cref="IMultiPlaneContext"/> onto the ambient asynchronous execution flow
    /// and returns an idempotent <see cref="IDisposable"/> token that restores the prior context upon disposal.
    /// </summary>
    /// <param name="context">The execution context to activate.</param>
    /// <returns>A disposable scope token that restores the previous context on disposal.</returns>
    IDisposable BeginScope(IMultiPlaneContext context);
}
