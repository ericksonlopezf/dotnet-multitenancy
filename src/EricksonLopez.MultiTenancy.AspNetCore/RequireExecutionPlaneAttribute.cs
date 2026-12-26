// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;

namespace EricksonLopez.MultiTenancy.AspNetCore;

/// <summary>
/// Restricts an ASP.NET Core controller, action, gRPC service, or SignalR hub to specific <see cref="ExecutionPlane"/> boundaries.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class RequireExecutionPlaneAttribute : Attribute, IRequireExecutionPlaneMetadata
{
    /// <inheritdoc />
    public IReadOnlyList<ExecutionPlane> AllowedPlanes { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="RequireExecutionPlaneAttribute"/> class.
    /// </summary>
    /// <param name="allowedPlanes">One or more permitted execution planes (none may be <see cref="ExecutionPlane.Unspecified"/>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="allowedPlanes"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="allowedPlanes"/> is empty or contains <see cref="ExecutionPlane.Unspecified"/>.</exception>
    public RequireExecutionPlaneAttribute(params ExecutionPlane[] allowedPlanes)
    {
        ArgumentNullException.ThrowIfNull(allowedPlanes);

        if (allowedPlanes.Length == 0)
        {
            throw new ArgumentException("At least one allowed execution plane must be specified.", nameof(allowedPlanes));
        }

        var validated = new ExecutionPlane[allowedPlanes.Length];
        for (var i = 0; i < allowedPlanes.Length; i++)
        {
            if (allowedPlanes[i] == ExecutionPlane.Unspecified)
            {
                throw new ArgumentException("ExecutionPlane.Unspecified cannot be used as a required plane.", nameof(allowedPlanes));
            }

            validated[i] = allowedPlanes[i];
        }

        AllowedPlanes = validated;
    }
}
