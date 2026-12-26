// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace EricksonLopez.MultiTenancy.AotSmokeTest;

[JsonSerializable(typeof(TenantId))]
[JsonSerializable(typeof(Dictionary<TenantId, string>))]
[JsonSerializable(typeof(TenantInfo))]
internal sealed partial class AotSmokeJsonContext : JsonSerializerContext
{
}
