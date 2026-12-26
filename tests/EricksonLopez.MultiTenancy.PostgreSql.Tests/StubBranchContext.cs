// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;

namespace EricksonLopez.MultiTenancy.PostgreSql.Tests;

public sealed class StubBranchContext : IBranchContext
{
    public Guid? BranchId { get; init; }

    public IReadOnlyList<Guid> AllowedBranchIds { get; init; } = Array.Empty<Guid>();

    public bool AllBranchesAllowed { get; init; }
}
