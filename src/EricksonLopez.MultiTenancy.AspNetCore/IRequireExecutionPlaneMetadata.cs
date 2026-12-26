// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System.Collections.Generic;

namespace EricksonLopez.MultiTenancy.AspNetCore;

/// <summary>
/// Defines endpoint metadata restricting execution to one or more authorized <see cref="ExecutionPlane"/> values.
/// </summary>
public interface IRequireExecutionPlaneMetadata
{
    /// <summary>
    /// Gets the non-empty list of execution planes permitted to invoke the target endpoint.
    /// </summary>
    IReadOnlyList<ExecutionPlane> AllowedPlanes { get; }
}
