// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;

namespace EricksonLopez.MultiTenancy.Abstractions.Tests;

internal sealed class StubMultiPlaneContext : IMultiPlaneContext
{
    public ExecutionPlane Plane { get; init; }
    public TenantId TenantId { get; init; }
    public Guid? CompanyId { get; init; }
    public Guid? BranchId { get; init; }
    public Guid? UserId { get; init; }
    public Guid? ServicePrincipalId { get; init; }
    public string? CorrelationId { get; init; }
    public bool IsAuthenticated { get; init; } = true;
    public bool IsBackgroundExecution { get; init; }
}
