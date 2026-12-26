// Copyright © Erickson Lopez. MIT License.
using System.Collections.Generic;
using System.Text.Json.Serialization;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level02_FullConfiguration;

namespace EricksonLopez.MultiTenancy.Showcase.Infrastructure;

[JsonSourceGenerationOptions(WriteIndented = false, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(TenantId))]
[JsonSerializable(typeof(TenantInfo))]
[JsonSerializable(typeof(Dictionary<TenantId, string>))]
[JsonSerializable(typeof(SampleTenantSettings))]
[JsonSerializable(typeof(Invoice))]
[JsonSerializable(typeof(Customer))]
[JsonSerializable(typeof(List<Invoice>))]
public sealed partial class ShowcaseJsonContext : JsonSerializerContext
{
}
