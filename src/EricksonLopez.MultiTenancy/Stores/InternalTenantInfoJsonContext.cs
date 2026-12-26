// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System.Text.Json.Serialization;

namespace EricksonLopez.MultiTenancy.Stores;

/// <summary>
/// Source-generated JSON serialization metadata for <see cref="TenantInfo"/> in Native AOT environments.
/// </summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(TenantInfo))]
internal sealed partial class InternalTenantInfoJsonContext : JsonSerializerContext
{
}
