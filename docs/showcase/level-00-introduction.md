# Showcase Level 00: Conceptual Foundations & Core Primitives

> **Showcase Source:** [`samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level00_Conceptual/ConceptualOverview.cs`](../../samples/EricksonLopez.MultiTenancy.Showcase/Levels/Level00_Conceptual/ConceptualOverview.cs)  
> **Packages Covered:** `EricksonLopez.MultiTenancy.Abstractions`

---

## 1. Overview

Level 00 establishes the zero-dependency domain primitives in `EricksonLopez.MultiTenancy.Abstractions` before adding HTTP middleware or database drivers:

1. **Strongly-Typed Non-Empty Identity (`TenantId`):** 128-bit `readonly record struct` backed by UUIDv7 (`NewId()`), span parsing (`Create`, `TryCreate`, `From`, `ISpanParsable`), UTF-8/UTF-16 formatting (`TryFormat`), and deterministic `Empty` sentinel (`ADR-004`).
2. **5-Plane Classifier & Feature Flags (`ExecutionPlane`, `FeatureFlag`):** Wire-code serialization (`ToWireCode`, `TryParseWireCode`) and strongly-typed tenant feature codes.
3. **Immutable Metadata & Native AOT Serialization (`TenantInfo`, `ShowcaseJsonContext`):** Source-generated JSON serialization for both scalar `TenantId` values and `Dictionary<TenantId, string>` keys via `TenantIdJsonConverter` (`ReadAsPropertyName`/`WriteAsPropertyName`) plus `TenantIdTypeConverter`.

---

## 2. Compiled Showcase Walkthrough (`ConceptualOverview.cs`)

```csharp
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Features;
using EricksonLopez.MultiTenancy.Serialization;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using EricksonLopez.Result;

// 1. Strongly-typed TenantId backed by Guid (UUIDv7)
TenantId newId = TenantId.NewId();
TenantId parsedFromGuid = TenantId.Create(Guid.NewGuid());
TenantId parsedFromString = TenantId.Create("11111111-1111-1111-1111-111111111111");
TenantId parsedFromSpan = TenantId.Create("22222222-2222-2222-2222-222222222222".AsSpan());

// 2. Railway-oriented validation via Result<TenantId> (all three overloads)
Result<TenantId> validResult = TenantId.From(Guid.NewGuid());
Result<TenantId> validSpanResult = TenantId.From("33333333-3333-3333-3333-333333333333".AsSpan());
Result<TenantId> invalidResult = TenantId.From("invalid-guid-string");

// 3. Zero-allocation TryCreate & TryFormat (UTF-16 char + UTF-8 byte spans)
_ = TenantId.TryCreate("22222222-2222-2222-2222-222222222222".AsSpan(), out TenantId trySpanId);
Span<byte> utf8Buf = stackalloc byte[36];
_ = trySpanId.TryFormat(utf8Buf, out _);

// 4. 5-Plane wire codes & FeatureFlag
string tenantWire = ExecutionPlane.Tenant.ToWireCode();
_ = ExecutionPlaneExtensions.TryParseWireCode(tenantWire.AsSpan(), out ExecutionPlane parsedPlane);
var flag = new FeatureFlag("billing.multi-currency");

// 5. Native AOT JsonSerializerContext (scalars + Dictionary<TenantId, string> keys)
string serialized = JsonSerializer.Serialize(parsedFromString, ShowcaseJsonContext.Default.TenantId);
TenantId deserialized = JsonSerializer.Deserialize(serialized, ShowcaseJsonContext.Default.TenantId);

var dict = new Dictionary<TenantId, string> { [parsedFromString] = "acme-corp" };
string dictJson = JsonSerializer.Serialize(dict, ShowcaseJsonContext.Default.DictionaryTenantIdString);
_ = JsonSerializer.Deserialize(dictJson, ShowcaseJsonContext.Default.DictionaryTenantIdString);

// 6. TypeConverter binding
var typeConverter = TypeDescriptor.GetConverter(typeof(TenantId));
_ = typeConverter.ConvertFromInvariantString(parsedFromString.ToString());
```

---

## 3. Navigation

- **Back to Hub:** [Repository README](../../README.md)
- **Next Level:** [Level 01 — Quick Start & Registration](level-01-getting-started.md)
