# EricksonLopez.MultiTenancy

Native AOT-ready multi-tenancy library with 5-Plane topology, 1:N Holding hierarchies, and 4-layer Defense-in-Depth isolation for .NET 10.

[![CI](https://img.shields.io/github/actions/workflow/status/ericksonlopezf/dotnet-multitenancy/ci.yml?branch=main&style=for-the-badge&logo=githubactions&logoColor=white&label=CI)](https://github.com/ericksonlopezf/dotnet-multitenancy/actions)
[![Coverage](https://img.shields.io/codecov/c/github/ericksonlopezf/dotnet-multitenancy?style=for-the-badge&logo=codecov&logoColor=white)](https://codecov.io/gh/ericksonlopezf/dotnet-multitenancy)
[![Quality Gate](https://img.shields.io/sonar/quality_gate/ericksonlopezf_dotnet-multitenancy?server=https%3A%2F%2Fsonarcloud.io&style=for-the-badge&logo=sonarcloud&logoColor=white)](https://sonarcloud.io/summary/new_code?id=ericksonlopezf_dotnet-multitenancy)
[![Mutation Score](https://img.shields.io/badge/Mutation_Score-96.47%25-brightgreen?style=for-the-badge&logo=stryker&logoColor=white)](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/mutation-score.md)
[![NuGet](https://img.shields.io/nuget/v/EricksonLopez.MultiTenancy?style=for-the-badge&logo=nuget&logoColor=white&color=512BD4)](https://www.nuget.org/packages/EricksonLopez.MultiTenancy)
[![NuGet Downloads](https://img.shields.io/nuget/dt/EricksonLopez.MultiTenancy?style=for-the-badge&logo=nuget&logoColor=white&color=004880)](https://www.nuget.org/packages/EricksonLopez.MultiTenancy)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg?style=for-the-badge)](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/LICENSE)
[![.NET](https://img.shields.io/badge/.NET_10_LTS-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com)
[![NativeAOT](https://img.shields.io/badge/NativeAOT-Compatible-brightgreen?style=for-the-badge)](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot)

---

`EricksonLopez.MultiTenancy` is a foundational, Native AOT-first multi-tenancy ecosystem engineered for **.NET 10.0 LTS** applications built with **Clean Architecture**, **Domain-Driven Design (DDD)**, and relational persistence engines (**PostgreSQL**, **Microsoft SQL Server**, **MySQL**, **MariaDB**, **Oracle**, and **SQLite**). 

The architecture is founded upon an absolute, non-negotiable security invariant:

> **A single defective layer must not be able to destroy tenant isolation (Defense-in-Depth).**

By coupling explicit application parameterization, scoped write-once accessors, and transaction-scoped database session contexts (`SET LOCAL` for PostgreSQL Row Level Security, `sp_set_session_context` for SQL Server), the ecosystem eliminates ambient state leakage across recycled connection pools, rejects brittle dynamic SQL string rewriting, enforces compile-time Roslyn diagnostic rules, and guarantees zero heap allocations on identifier comparisons and resolution hot paths.

---

## Table of Contents

- [What Problem It Solves](#-what-problem-it-solves)
  - [Traditional Multi-Tenancy Anti-Patterns](#traditional-multi-tenancy-anti-patterns)
  - [How EricksonLopez.MultiTenancy Solves This](#how-ericksonlopezmultitenancy-solves-this)
  - [When to Use vs. When NOT to Use](#when-to-use-vs-when-not-to-use)
- [Key Features](#-key-features)
- [Ecosystem](#-ecosystem)
- [Documentation](#-documentation)
  - [Step-by-Step Interactive Showcase (Levels 00 to 11)](#-step-by-step-interactive-showcase-levels-00-to-11)
  - [Technical Reference & Architecture Guides](#-technical-reference--architecture-guides)
- [Installation](#-installation)
  - [Core Engine & Abstractions](#core-engine--abstractions)
  - [Web & ASP.NET Core Hosting](#web--aspnet-core-hosting)
  - [Relational Database Dialects](#relational-database-dialects)
  - [Observability & Testing](#observability--testing)
- [Quick Start](#-quick-start)
  - [1. Strongly-Typed Tenant Identity](#1-strongly-typed-tenant-identity)
  - [2. Dependency Injection & Pipeline Configuration](#2-dependency-injection--pipeline-configuration)
  - [3. Explicit SQL Queries with Dapper (Layer 1)](#3-explicit-sql-queries-with-dapper-layer-1)
  - [4. PostgreSQL Row Level Security Enforcement (Layers 3 & 4)](#4-postgresql-row-level-security-enforcement-layers-3--4)
  - [5. Isolated Background Processing](#5-isolated-background-processing)
- [Core Use Cases](#-core-use-cases)
  - [1. Clean Architecture & CQRS Query Handlers](#1-clean-architecture--cqrs-query-handlers)
  - [2. Multi-Strategy Resolution with Fail-Closed Conflict Detection](#2-multi-strategy-resolution-with-fail-closed-conflict-detection)
  - [3. Per-Tenant Configuration & Feature Options](#3-per-tenant-configuration--feature-options)
  - [4. Background Job & Message Queue Consumers](#4-background-job--message-queue-consumers)
  - [5. Per-Tenant Authentication Schemes & Dynamic Cookies](#5-per-tenant-authentication-schemes--dynamic-cookies)
  - [6. Database-per-Tenant Dynamic Connection Routing](#6-database-per-tenant-dynamic-connection-routing)
- [Configuration & Integrations](#-configuration--integrations)
  - [ASP.NET Core & Minimal APIs](#aspnet-core--minimal-apis)
  - [OpenTelemetry Tracing & Metrics](#opentelemetry-tracing--metrics)
  - [Multi-Tenancy Health Checks](#multi-tenancy-health-checks)
  - [Caching & Tenant Store Strategies](#caching--tenant-store-strategies)
  - [Roslyn Diagnostic Analyzers Reference](#roslyn-diagnostic-analyzers-reference)
  - [Organization Hierarchy Interfaces](#organization-hierarchy-interfaces)
  - [Cross-Tenant Platform Admin Context](#cross-tenant-platform-admin-context)
  - [HTTP Remote Tenant Store](#http-remote-tenant-store)
- [Testing & Quality](#-testing--quality)
  - [Testing Primitives & Doubles](#testing-primitives--doubles)
  - [Unit & Integration Test Example](#unit--integration-test-example)
  - [Architectural Boundary Verification](#architectural-boundary-verification)
  - [Quality Gate & Mutation Testing Metrics](#quality-gate--mutation-testing-metrics)
- [Performance Benchmarks](#-performance-benchmarks)
  - [Primary Operations Benchmark](#primary-operations-benchmark)
  - [Multi-Strategy Resolution & Conflict Detection](#multi-strategy-resolution--conflict-detection)
  - [Relational Database Session & Parameter Injection](#relational-database-session--parameter-injection)
- [Compatibility & Technical Matrix](#-compatibility--technical-matrix)
  - [Framework & Compilation Target Matrix](#framework--compilation-target-matrix)
  - [Relational Database Dialect Isolation Matrix](#relational-database-dialect-isolation-matrix)
  - [HTTP Status Code & Security Error Mapping](#http-status-code--security-error-mapping)
- [Architecture & Design Principles](#-architecture--design-principles)
  - [4-Layer Defense-in-Depth Model](#4-layer-defense-in-depth-model)
  - [Request Resolution Lifecycle Sequence](#request-resolution-lifecycle-sequence)
  - [Tenant Context Lifecycle State Machine](#tenant-context-lifecycle-state-machine)
  - [Package Layering & Dependency Hierarchy](#package-layering--dependency-hierarchy)
  - [Tenant Isolation & RLS Invariant Boundaries](#tenant-isolation--rls-invariant-boundaries)
- [Best Practices & Anti-Patterns](#-best-practices--anti-patterns)
- [Troubleshooting & Common Pitfalls](#-troubleshooting--common-pitfalls)
- [Part of the EricksonLopez Ecosystem](#-part-of-the-ericksonlopez-ecosystem)
- [Contributing](#-contributing)
- [License](#-license)

---

## 🎯 What Problem It Solves

### Traditional Multi-Tenancy Anti-Patterns

1. **The Fragile Illusion of Application-Only Filtering:**
   Legacy libraries rely exclusively on runtime AST/regex SQL string rewriting or Entity Framework Core Global Query Filters (`HasQueryFilter`). If an engineer executes a raw Dapper query, uses a subquery, joins an un-mapped view, or invokes a native stored procedure, the filter is omitted and tenant isolation collapses silently.
2. **Connection Pool Contamination & Session Bleeding:**
   Setting session-level database state (`SET app.current_tenant = 'tenant-a'`) binds state to the physical connection. When ADO.NET returns the connection to the connection pool, subsequent requests for Tenant B reusing that connection inherit Tenant A's session context, triggering catastrophic cross-tenant data leaks.
3. **Ambient State Bleeding & Captive Singletons:**
   Storing mutable tenant context in static `AsyncLocal<T>` slots causes ambient context leakage across un-awaited tasks and background worker threads. Furthermore, resolving scoped tenant accessors inside Singleton-lifetime services creates *captive dependencies*, permanently freezing the tenant context of the first request that hit the server.
4. **Tenant Identifier Spoofing via Ambiguous Resolution:**
   Allowing unauthenticated HTTP headers (`X-Tenant-ID`) to silently override cryptographically validated JWT claims allows malicious actors to escalate privileges and access unauthorized tenant partitions.
5. **Memory Allocation Overhead & Reflection Bottlenecks:**
   Representing tenant identifiers as generic heap strings (`string TenantId`) causes continuous heap allocations, garbage collection pressure, and hash collisions. Relying on heavy runtime reflection prevents modern compilation targets such as **Native AOT** and assembly trimming.

### How EricksonLopez.MultiTenancy Solves This

- 🛡️ **4-Layer Defense-in-Depth:** Application-level parameterization (`WHERE tenant_id = @TenantId`), scoped accessor validation, transaction-scoped database session binding, and database-level Row Level Security (RLS) operate collaboratively so no single code defect can breach tenant boundaries.
- 🔒 **Transaction-Scoped Database Isolation (`SET LOCAL`):** Database context variables are bound strictly to the transaction lifecycle via `SET LOCAL` (PostgreSQL) or `sp_set_session_context` (SQL Server). When a transaction completes (`COMMIT` or `ROLLBACK`), the database automatically purges the variable, returning clean connections to the pool.
- 🧱 **Immutable, Zero-Allocation Struct `TenantId`:** A 128-bit `Guid`-backed readonly record struct implementing `IEquatable<TenantId>` and `IComparable<TenantId>` with safe stack span parsing (`TenantId.TryCreate`) and zero heap boxing.
- 🚦 **Fail-Closed Resolution Precedence (ADR-008):** Cryptographically verified JWT claims strictly supersede client-controlled data. If multiple resolution strategies yield conflicting tenant identifiers, the pipeline immediately fails closed — emitting **HTTP 409 Conflict** (when `WriteProblemDetailsOnConflict = true`) or throwing `TenantResolutionConflictException` (when `false`).
- 🕵️ **Compile-Time Roslyn Analyzers:** Analyzers `ELMT001`, `ELMT002`, `ELMT003`, and `ELMT004` intercept static context leaks, captive singleton injections, un-scoped Dapper queries, and RLS-bypassing database superuser credentials directly during compilation.
- ⚡ **Native AOT & Trimming Engineered:** 13 of 15 runtime packages ship with `<IsAotCompatible>true</IsAotCompatible>` and `<EnableTrimAnalyzer>true</EnableTrimAnalyzer>` (`SqlServer` and `Oracle` explicitly opt out due to upstream ADO.NET driver reflection constraints; `Dapper` and `PostgreSql` are `Partial` under `EX-AOT-PARTIAL` when using vanilla Dapper materialization).

### When to Use vs. When NOT to Use
- **When to Use:** Use `EricksonLopez.MultiTenancy` for multi-tenant SaaS backends requiring fail-closed claim-first resolution, 1:N organizational hierarchies (`Company`/`Branch`), 5-plane execution boundaries, `IDistributedCache` key partitioning, and database-level isolation (PostgreSQL `SET LOCAL` RLS, SQL Server `SESSION_CONTEXT`, Oracle VPD, MySQL/MariaDB invoker views, or SQLite DB-per-tenant).
- **When NOT to Use:** Do not install for single-tenant services with zero tenant partitioning, and do not use it as a substitute for RBAC/ABAC authorization policies or EF Core global query filters (`ADR-001` / `ADR-005`).

---

## ⚡ Key Features

- 🛡️ **4-Layer Defense-in-Depth Architecture:** Guarantees isolation even if application code fails to apply a WHERE filter.
- 🚀 **Zero-Allocation `TenantId` Primitives:** 128-bit stack struct with explicit UTF-8 JSON converters and span parsing.
- 🔒 **Transaction-Scoped RLS Integration:** Native adapters for PostgreSQL RLS, SQL Server `SESSION_CONTEXT`, MySQL/MariaDB session variables, Oracle VPD, and SQLite DB-per-tenant.
- ⚡ **Native AOT & Trimming Ready:** 13 of 15 runtime packages compile cleanly with `<IsAotCompatible>true</IsAotCompatible>` (`SqlServer` and `Oracle` documented as driver-limited).
- 🕵️ **Dedicated Roslyn Static Analyzers:** Built-in compiler rules (`ELMT001`–`ELMT004`) with automated CodeFixes enforcing lifecycle, DI, query, and role safety.
- 🏢 **5-Plane & 1:N Holding Topology:** First-class `ExecutionPlane` (`Control`, `Tenant`, `M2M`, `Bootstrap`), `IMultiPlaneContext`, `ICompanyContext`, `IBranchContext`, `IOrganizationContext`, and `MultiTenantJobExecutor`.
- 🚦 **Fail-Closed Strategy Conflict Resolution:** Automatic detection and rejection of conflicting tenant resolution vectors (ADR-008).
- 🔄 **Isolated Background Scope Factory:** `ITenantScopeFactory` creates clean, isolated DI service scopes for non-HTTP background workers and message queue consumers.
- 🍪 **Per-Tenant Authentication & Options:** Dynamic cookie event validation, per-tenant options caching, and scheme routing.
- 📊 **Native OpenTelemetry Instrumentation:** Distributed tracing (`TenantActivitySource`), metrics (`TenantMetrics`), and W3C Baggage propagation.
- 🧪 **Comprehensive Test Doubles & Harnesses:** Built-in `FakeTenantStore`, `FakeTenantResolutionStrategy`, and `TenantContextBuilder` for frictionless unit and integration testing.

---

## 📦 Ecosystem

| Package | Version | Description |
|---|---|---|
| [`EricksonLopez.MultiTenancy.Abstractions`](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.Abstractions) | [![NuGet](https://img.shields.io/nuget/v/EricksonLopez.MultiTenancy.Abstractions?style=flat-square)](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.Abstractions) | Foundational contracts: `TenantId`, `ITenantInfo`, `ITenantContext`, `IMultiPlaneContext`, `ExecutionPlane`, `ITenantScope`, and `TenantErrors`. |
| [`EricksonLopez.MultiTenancy`](https://www.nuget.org/packages/EricksonLopez.MultiTenancy) | [![NuGet](https://img.shields.io/nuget/v/EricksonLopez.MultiTenancy?style=flat-square)](https://www.nuget.org/packages/EricksonLopez.MultiTenancy) | Core engine: `ScopedTenantContextAccessor`, `DefaultTenantScopeFactory`, `MultiTenantJobExecutor`, `InMemoryTenantStore`, and `CachedTenantStore`. |
| [`EricksonLopez.MultiTenancy.Analyzers`](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.Analyzers) | [![NuGet](https://img.shields.io/nuget/v/EricksonLopez.MultiTenancy.Analyzers?style=flat-square)](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.Analyzers) | Roslyn analyzers: static field leaks (`ELMT001`), singleton captivity (`ELMT002`), un-scoped Dapper queries (`ELMT003`), superuser connection strings (`ELMT004`). |
| [`EricksonLopez.MultiTenancy.AspNetCore`](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.AspNetCore) | [![NuGet](https://img.shields.io/nuget/v/EricksonLopez.MultiTenancy.AspNetCore?style=flat-square)](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.AspNetCore) | ASP.NET Core resolution middleware, JWT/Host/Route/Header strategies, `.RequireTenant()` endpoint filters. |
| [`EricksonLopez.MultiTenancy.Authentication`](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.Authentication) | [![NuGet](https://img.shields.io/nuget/v/EricksonLopez.MultiTenancy.Authentication?style=flat-square)](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.Authentication) | Per-tenant authentication schemes, cookie validation events, dynamic scheme routing. |
| [`EricksonLopez.MultiTenancy.Caching`](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.Caching) | [![NuGet](https://img.shields.io/nuget/v/EricksonLopez.MultiTenancy.Caching?style=flat-square)](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.Caching) | Multi-tenant distributed cache key partitioning (`IDistributedCache`) and isolation decorator. |
| [`EricksonLopez.MultiTenancy.Configuration`](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.Configuration) | [![NuGet](https://img.shields.io/nuget/v/EricksonLopez.MultiTenancy.Configuration?style=flat-square)](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.Configuration) | `IConfiguration` and `IOptionsMonitor`-backed tenant store for file-based configuration. |
| [`EricksonLopez.MultiTenancy.Dapper`](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.Dapper) | [![NuGet](https://img.shields.io/nuget/v/EricksonLopez.MultiTenancy.Dapper?style=flat-square)](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.Dapper) | Dapper parameter builders and query parameter helpers (`WithTenant`, `CreateTenantParameters`). |
| [`EricksonLopez.MultiTenancy.PostgreSql`](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.PostgreSql) | [![NuGet](https://img.shields.io/nuget/v/EricksonLopez.MultiTenancy.PostgreSql?style=flat-square)](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.PostgreSql) | PostgreSQL Row Level Security (RLS) enforcement via transaction-scoped `SET LOCAL` + `PostgreSqlTenantStore`. |
| [`EricksonLopez.MultiTenancy.SqlServer`](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.SqlServer) | [![NuGet](https://img.shields.io/nuget/v/EricksonLopez.MultiTenancy.SqlServer?style=flat-square)](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.SqlServer) | SQL Server `SESSION_CONTEXT` management via `sp_set_session_context` and security policies. |
| [`EricksonLopez.MultiTenancy.MySql`](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.MySql) | [![NuGet](https://img.shields.io/nuget/v/EricksonLopez.MultiTenancy.MySql?style=flat-square)](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.MySql) | MySQL session variable isolation (`@app_tenant_id`) and connection scoping. |
| [`EricksonLopez.MultiTenancy.MariaDb`](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.MariaDb) | [![NuGet](https://img.shields.io/nuget/v/EricksonLopez.MultiTenancy.MariaDb?style=flat-square)](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.MariaDb) | MariaDB session variable isolation (`@app_tenant_id`) and connection scoping. |
| [`EricksonLopez.MultiTenancy.Oracle`](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.Oracle) | [![NuGet](https://img.shields.io/nuget/v/EricksonLopez.MultiTenancy.Oracle?style=flat-square)](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.Oracle) | Oracle Virtual Private Database (VPD) and `DBMS_SESSION.SET_IDENTIFIER` integration. |
| [`EricksonLopez.MultiTenancy.Sqlite`](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.Sqlite) | [![NuGet](https://img.shields.io/nuget/v/EricksonLopez.MultiTenancy.Sqlite?style=flat-square)](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.Sqlite) | SQLite database-per-tenant (`ISqliteTenantConnectionFactory`) and temp table session context. |
| [`EricksonLopez.MultiTenancy.OpenTelemetry`](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.OpenTelemetry) | [![NuGet](https://img.shields.io/nuget/v/EricksonLopez.MultiTenancy.OpenTelemetry?style=flat-square)](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.OpenTelemetry) | Distributed tracing (`TenantActivitySource`), W3C Baggage propagation, metrics (`TenantMetrics`). |
| [`EricksonLopez.MultiTenancy.Testing`](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.Testing) | [![NuGet](https://img.shields.io/nuget/v/EricksonLopez.MultiTenancy.Testing?style=flat-square)](https://www.nuget.org/packages/EricksonLopez.MultiTenancy.Testing) | Test doubles: `FakeTenantStore`, `FakeTenantResolutionStrategy`, `TenantContextBuilder`, `FakeDbInfrastructure`. |

---

## 📚 Documentation

> 🌐 **Official Documentation Hub:** [https://github.com/ericksonlopezf/dotnet-multitenancy/tree/main/docs](https://github.com/ericksonlopezf/dotnet-multitenancy/tree/main/docs) | **Portal:** [Library Landing](https://ericksonlopez.dev/libraries/multitenancy/) · [Conceptual Docs](https://ericksonlopez.dev/docs/multitenancy/) · [API Reference](https://ericksonlopez.dev/api-reference/multitenancy/)

### 🎓 Step-by-Step Interactive Showcase (Levels 00 to 11)

| Level | Topic | Description |
|---|---|---|
| [**Level 00**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/showcase/level-00-introduction.md) | **Conceptual Foundations** | `TenantId` struct invariants, `Result<TenantId>`, `TenantInfo`, `TenantContext`, and JSON serialization |
| [**Level 01**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/showcase/level-01-getting-started.md) | **Quick Start & Registration** | Minimal DI setup (`AddMultiTenancy`, `AddAspNetCoreMultiTenancy`), `InMemoryTenantStore`, and `.RequireTenant()` |
| [**Level 02**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/showcase/level-02-resolution-strategies.md) | **Full Configuration & Strategies** | Multi-strategy precedence, `ConfigurationTenantStore`, `HttpRemoteTenantStore`, `CachedTenantStore`, and per-tenant options |
| [**Level 03**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/showcase/level-03-database-per-tenant.md) | **Real-World Use Cases** | Dapper repositories (`CreateTenantParameters`), Minimal API route groups, and `TenantCookieAuthenticationEvents` |
| [**Level 04**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/showcase/level-04-shared-database-rls.md) | **Advanced Dialect Integration** | `PostgreSqlTenantStore` and transaction-scoped isolation across PostgreSQL, SQL Server, MySQL, MariaDB, Oracle, and SQLite |
| [**Level 05**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/showcase/level-05-aspnetcore-integration.md) | **Background Processing** | Isolated DI scopes via `ITenantScopeFactory.CreateScope(tenant)`, `BackgroundService` workers, and `AmbientTenantContextHolder` |
| [**Level 06**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/showcase/level-06-per-tenant-auth.md) | **Fail-Closed Error Handling** | ADR-008 conflict detection (`TenantResolutionConflictException` / HTTP 409), `TenantInactiveException`, and `TenantErrors` |
| [**Level 07**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/showcase/level-07-native-aot-and-performance.md) | **Scalability & DB-per-Tenant** | `SqliteTenantConnectionFactory` physical DB-per-tenant routing and high-concurrency `CachedTenantStore` stampede protection |
| [**Level 08**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/showcase/level-08-telemetry-and-testing.md) | **Enterprise Customization** | Custom `ITenantInfo` records (`AddMultiTenancy<TTenant>()`), custom `ITenantStore<TTenant>`, and custom `ITenantResolutionStrategy` |
| [**Level 09**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/showcase/level-09-observability.md) | **Observability & Health Checks** | `TenantActivitySource`, `ITenantTraceEnricher`, `TenantMetrics`, opt-in W3C Baggage, and `AddMultiTenancyHealthCheck` |
| [**Level 10**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/showcase/level-10-enterprise-architecture.md) | **Enterprise Architecture** | 4-layer Defense-in-Depth orchestration, Clean Architecture services, and unit testing with `TenantContextBuilder` & `FakeDbConnection` |
| [**Level 11**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/showcase/level-11-comprehensive-api-coverage.md) | **Comprehensive API Coverage** | End-to-end verification of 1:N Organization hierarchies, `TenantDistributedCacheDecorator`, 5-Plane execution, and all 16 packages |

> 📘 Runnable showcase project implementation: [**Showcase Sample Application**](https://github.com/ericksonlopezf/dotnet-multitenancy/tree/main/samples/EricksonLopez.MultiTenancy.Showcase)

### 📖 Technical Reference & Architecture Guides

- [**System Architecture & Invariants**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/architecture.md) — Comprehensive architectural blueprint, DI lifetimes, package layering, and safety invariants.
- [**System Overview & Blueprint**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/system-overview.md) — End-to-end request flow diagram and component interaction topology.
- [**Master Feature Matrix**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/master-feature-matrix.md) — Module-by-module capability inventory, Native AOT verification, and dialect matrices across all 16 packages.
- [**Testing Strategy & Mutation Gates**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/testing-strategy.md) — Detailed verification matrices, mutation testing gates, and engineering strategy.
- [**Public API Inventory**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/api-inventory.md) — Complete 9-column inventory of public types, overloads, and analyzer rules across all 16 packages ([showcase copy](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/showcase/api-inventory.md)).
- [**Functional Map & Invariants**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/showcase/functional-map.md) — End-to-end 5-Plane and 1:N Holding transitions backed by formal invariant axes.
- [**Official API Reference (Microsoft Learn)**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/api-reference.md) — 12-section contract documentation across all 16 packages.
- [**Architectural Decision Records (ADRs)**](https://github.com/ericksonlopezf/dotnet-multitenancy/tree/main/docs/adr) — Formal ADR-001 through ADR-012 plus Discard Records (ADR-D01 to ADR-D04).
- [**Roslyn Diagnostic Rules (`docs/rules/`)**](https://github.com/ericksonlopezf/dotnet-multitenancy/tree/main/docs/rules) — Technical rule specifications for `ELMT001`, `ELMT002`, `ELMT003`, and `ELMT004`.
- [**Benchmark Plan & Budgets**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/benchmark-plan.md) — Performance budgets, allocation limits, and benchmark suite architecture.
- [**Benchmark Results & Evidence**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/benchmark-results.md) — Competitive benchmarks vs legacy reflection and ambient models.
- [**Quality Gates & DevSecOps**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/quality-gates.md) — Automated quality gates, SonarCloud, Stryker, and Native AOT policies.
- [**Testing & Mutation Audit Report**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/testing-audit-report.md) — Test inventory, mutation scores breakdown (`>= 95%` CI gate), and ArchUnit rules.
- [**Security Threat Model (STRIDE)**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/security.md) — Threat model, attack vectors, precedence guarantees, and mitigations.
- [**PostgreSQL Row Level Security (RLS)**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/rls.md) — Transaction-scoped `SET LOCAL` integration, `FORCE ROW LEVEL SECURITY`, and restrictive policies.
- [**Database Dialects Matrix**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/dialects.md) — Multi-database comparison across PostgreSQL, SQL Server, MySQL, MariaDB, Oracle, and SQLite.
- [**Background Processing Guide**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/background-jobs.md) — Scoping background jobs and message queue handlers with `ITenantScopeFactory`.
- [**Per-Tenant Authentication**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/per-tenant-auth.md) — Per-tenant authentication schemes, options cache, and cookie security events.
- [**Performance & Native AOT Guide**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/performance.md) — Zero-allocation struct designs, span parsing, and trimming compatibility.
- [**Testing Strategy & Quality Gates**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/testing-strategy.md) — Test suite architecture, 100% coverage policy, and Stryker mutation testing gates.
- [**CI/CD & DevSecOps Pipelines**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/ci-cd-and-quality.md) — Pipeline architecture, Sigstore SLSA provenance, and NuGet OIDC release automation.
- [**Best Practices & Roslyn Analyzers**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/best-practices.md) — Coding standards and compiler diagnostic rules (`ELMT001`–`ELMT004`).
- [**Cookbook & Engineering Recipes**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/cookbook.md) — 24 production-ready engineering recipes covering 5-Plane execution, 1:N holding jobs, distributed cache partitioning, and 6 DB dialects.
- [**Troubleshooting & Diagnostics**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/troubleshooting.md) — Detailed remediation for resolution conflicts, RLS issues, and captive dependencies.
- [**Feature Status Matrix**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/feature-matrix.md) — Module-by-module feature status, central package management, and framework support.
- [**Architectural FAQ**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/faq.md) — Frequently asked architectural and security questions.
- [**Migration Guide**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/migration.md) — Step-by-step migration guide from legacy multi-tenancy packages.
- [**Migration Guide (`v2.0.0 -> v3.0.0`)**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/migration-v3.md) — Consolidated `v3.0.0` breaking changes (`BC-018`–`BC-022`), package layout, and dependency upgrades.
- [**Competitive Functional Parity Audit**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/competitive-audit.md) — In-depth architectural and functional comparison vs alternative libraries.

---

## 📥 Installation

### Core Engine & Abstractions

```bash
# Core abstractions, TenantId struct, and contracts (Layer 0)
dotnet add package EricksonLopez.MultiTenancy.Abstractions

# Core engine, scoped accessors, and scope factory (Layer 1)
dotnet add package EricksonLopez.MultiTenancy

# Compile-time Roslyn static analyzers (Layer 2)
dotnet add package EricksonLopez.MultiTenancy.Analyzers
```

### Web & ASP.NET Core Hosting

```bash
# ASP.NET Core resolution middleware, strategies, and endpoint filters (Layer 3)
dotnet add package EricksonLopez.MultiTenancy.AspNetCore

# Per-tenant authentication schemes and dynamic cookie events
dotnet add package EricksonLopez.MultiTenancy.Authentication

# IConfiguration and IOptionsMonitor-backed tenant store
dotnet add package EricksonLopez.MultiTenancy.Configuration
```

### Relational Database Dialects

```bash
# Dapper parameter builders and query helpers (Layer 4)
dotnet add package EricksonLopez.MultiTenancy.Dapper

# Choose your database dialect engine adapter (Layer 5):
dotnet add package EricksonLopez.MultiTenancy.PostgreSql
dotnet add package EricksonLopez.MultiTenancy.SqlServer
dotnet add package EricksonLopez.MultiTenancy.MySql
dotnet add package EricksonLopez.MultiTenancy.MariaDb
dotnet add package EricksonLopez.MultiTenancy.Oracle
dotnet add package EricksonLopez.MultiTenancy.Sqlite
```

### Observability & Testing

```bash
# Multi-tenant distributed cache key partitioning (IDistributedCache)
dotnet add package EricksonLopez.MultiTenancy.Caching

# OpenTelemetry distributed tracing and metrics (Layer 6)
dotnet add package EricksonLopez.MultiTenancy.OpenTelemetry

# Testing doubles and unit testing harnesses (Layer 7)
dotnet add package EricksonLopez.MultiTenancy.Testing
```

---

## 🚀 Quick Start

### 1. Strongly-Typed Tenant Identity

```csharp
using EricksonLopez.MultiTenancy;

// 1. Immutable 128-bit readonly record struct backed by Guid
var tenantId = TenantId.Create("11111111-1111-1111-1111-111111111111");

// 2. Safe stack-allocated span parsing (Zero heap allocations)
if (TenantId.TryCreate("22222222-2222-2222-2222-222222222222", out var parsedId))
{
    Console.WriteLine($"Successfully parsed: {parsedId}");
}

// 3. Domain tenant metadata entity
var tenantInfo = new TenantInfo(
    id: tenantId,
    name: "acme-corp",
    isActive: true);
```

### 2. Dependency Injection & Pipeline Configuration

```csharp
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

// 1. Register core multi-tenancy engine
builder.Services.AddMultiTenancy();

// 2. Register ASP.NET Core resolution pipeline (JWT claims enabled by default)
builder.Services.AddAspNetCoreMultiTenancy();

// 3. Register additional resolution strategies (Precedence: Claims > Host > Route > Header)
builder.Services.AddHostNameTenantStrategy();
builder.Services.AddRouteTenantStrategy("tenantId");

// 4. Seed an in-memory tenant store for local development
builder.Services.AddInMemoryTenantStore<TenantInfo>(store =>
{
    store.AddOrUpdate(new TenantInfo(
        id: TenantId.Create("11111111-1111-1111-1111-111111111111"),
        name: "acme",
        isActive: true));
    store.AddOrUpdate(new TenantInfo(
        id: TenantId.Create("22222222-2222-2222-2222-222222222222"),
        name: "globex",
        isActive: true));
});

var app = builder.Build();

// 5. Activate resolution middleware early in the request pipeline
app.UseMultiTenancy();

// 6. Define endpoints guarded with .RequireTenant()
app.MapGet("/api/tenant-profile", (ITenantContext tenantContext) =>
{
    var tenant = tenantContext.RequiredTenant;
    return Results.Ok(new { Tenant = tenant.Name, Id = tenant.Id.ToString() });
}).RequireTenant();

app.Run();
```

### 3. Explicit SQL Queries with Dapper (Layer 1)

```csharp
using System.Data.Common;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Dapper;

public class InvoiceRepository
{
    private readonly ITenantContext _tenantContext;
    private readonly DbConnection _connection;

    public InvoiceRepository(ITenantContext tenantContext, DbConnection connection)
    {
        _tenantContext = tenantContext;
        _connection = connection;
    }

    public async Task<IEnumerable<Invoice>> GetInvoicesAsync()
    {
        // Explicit parameterization ensures Layer 1 Defense-in-Depth
        var parameters = _tenantContext.CreateTenantParameters();

        return await _connection.QueryAsync<Invoice>(
            new CommandDefinition("SELECT * FROM invoices WHERE tenant_id = @TenantId", parameters));
    }
}
```

### 4. PostgreSQL Row Level Security Enforcement (Layers 3 & 4)

```csharp
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.PostgreSql;
using Npgsql;

public class SecureInvoiceService
{
    private readonly NpgsqlConnection _connection;
    private readonly ITenantContext _tenantContext;

    public SecureInvoiceService(NpgsqlConnection connection, ITenantContext tenantContext)
    {
        _connection = connection;
        _tenantContext = tenantContext;
    }

    public async Task ProcessOrdersAsync()
    {
        // Atomically opens connection and sets SET LOCAL app.current_tenant_id = :tenantId inside transaction
        await using var transaction = await _connection.BeginTenantTransactionAsync(_tenantContext);

        // Queries within this transaction are automatically filtered by PostgreSQL RLS
        var invoices = await _connection.QueryAsync<Invoice>(
            new CommandDefinition("SELECT * FROM invoices", transaction: transaction));

        await transaction.CommitAsync();
        // Transaction completion automatically wipes session context — zero state leakage to connection pool
    }
}
```

### 5. Isolated Background Processing

```csharp
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;

public class BackgroundReportWorker
{
    private readonly ITenantStore _store;
    private readonly ITenantScopeFactory _scopeFactory;

    public BackgroundReportWorker(ITenantStore store, ITenantScopeFactory scopeFactory)
    {
        _store = store;
        _scopeFactory = scopeFactory;
    }

    public async Task ExecuteTenantJobAsync(TenantId tenantId, CancellationToken ct)
    {
        // GetTenantAsync returns Result<ITenantInfo> — use IsSuccess to verify
        var result = await _store.GetTenantAsync(tenantId, ct);
        if (!result.IsSuccess || !result.Value.IsActive) return;

        // Creates an isolated DI scope with pre-populated Scoped ITenantContext
        await using var scope = _scopeFactory.CreateScope(result.Value);

        var reportEngine = scope.ServiceProvider.GetRequiredService<IReportGenerator>();
        await reportEngine.GenerateDailyAuditReportAsync(ct);
    }
}
```

---

## 💡 Core Use Cases

### 1. Clean Architecture & CQRS Query Handlers

In CQRS architectures, handlers enforce tenant boundaries through explicit constructor injection of `ITenantContext`, avoiding ambient static references.

```csharp
using System;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.Mediator;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Dapper;

public sealed record CustomerDto(Guid Id, string Name, string Email);

public sealed record GetCustomerByIdQuery(Guid CustomerId) : IQuery<CustomerDto?>;

public sealed class GetCustomerByIdHandler : IQueryHandler<GetCustomerByIdQuery, CustomerDto?>
{
    private readonly ITenantContext _tenantContext;
    private readonly DbConnection _dbConnection;

    public GetCustomerByIdHandler(ITenantContext tenantContext, DbConnection dbConnection)
    {
        _tenantContext = tenantContext;
        _dbConnection = dbConnection;
    }

    public async ValueTask<CustomerDto?> Handle(GetCustomerByIdQuery query, CancellationToken cancellationToken)
    {
        // CreateTenantParameters() returns a DynamicParameters bag pre-populated with @TenantId.
        var parameters = _tenantContext.CreateTenantParameters();
        parameters.Add("CustomerId", query.CustomerId);

        return await _dbConnection.QuerySingleOrDefaultAsync<CustomerDto>(
            new CommandDefinition(
                "SELECT id, name, email FROM customers WHERE id = @CustomerId AND tenant_id = @TenantId",
                parameters,
                cancellationToken: cancellationToken));
    }
}
```

### 2. Multi-Strategy Resolution with Fail-Closed Conflict Detection

Configure multi-tier resolution where authenticated tokens always take precedence over subdomains or headers. Conflicting vectors fail immediately (ADR-008).

```csharp
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.AspNetCore;

builder.Services.AddMultiTenancy();
builder.Services.AddAspNetCoreMultiTenancy();

// 1. Priority 1 (Default): Authenticated JWT Claims ('tenant_id', 'tid')
// 2. Priority 2: Subdomain / HostName Strategy (acme.platform.com -> 'acme')
builder.Services.AddHostNameTenantStrategy();

// 3. Priority 3: Route Value (/api/{tenantId}/orders)
builder.Services.AddRouteTenantStrategy("tenantId");

// 4. Priority 4: Internal Header Strategy (Opt-In for trusted API gateways; load secret from KMS/Vault)
string gatewaySecret = builder.Configuration["Gateway:SharedSecret"]
    ?? throw new InvalidOperationException("Gateway:SharedSecret must be configured.");

builder.Services.AddInternalHeaderTenantResolution(
    expectedSharedSecret: gatewaySecret,
    headerName: "X-Tenant-ID",          // optional, default is "X-Tenant-ID"
    secretHeaderName: "X-Gateway-Secret" // optional, default is "X-Gateway-Secret"
);
```

### 3. Per-Tenant Configuration & Feature Options

Bind configuration options dynamically per tenant without restarting the application.

```csharp
// In Program.cs:
builder.Services.AddPerTenantOptions<TenantPaymentGatewayOptions, TenantInfo>((options, tenant) =>
{
    options.MerchantId = $"MERCHANT_{tenant.Name.ToUpperInvariant()}";
    options.EnableCryptoCheckout = tenant.Name == "enterprise-corp";
});

public sealed class TenantPaymentGatewayOptions
{
    public string MerchantId { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public bool EnableCryptoCheckout { get; set; }
}
```

### 4. Background Job & Message Queue Consumers

Consume messages from RabbitMQ, Azure Service Bus, or Hangfire while guaranteeing strict tenant isolation.

```csharp
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;

public sealed class OrderPlacedConsumer
{
    private readonly ITenantStore _tenantStore;
    private readonly ITenantScopeFactory _scopeFactory;

    public OrderPlacedConsumer(ITenantStore tenantStore, ITenantScopeFactory scopeFactory)
    {
        _tenantStore = tenantStore;
        _scopeFactory = scopeFactory;
    }

    public async Task ConsumeAsync(OrderPlacedEvent message, CancellationToken ct)
    {
        // GetTenantAsync returns Result<ITenantInfo> — use IsSuccess and .Value
        var result = await _tenantStore.GetTenantAsync(message.TenantId, ct);
        if (!result.IsSuccess || !result.Value.IsActive)
        {
            throw new InvalidOperationException($"Invalid or inactive tenant {message.TenantId}");
        }

        // Creates a dedicated DI container scope with Scoped ITenantContext populated
        await using var scope = _scopeFactory.CreateScope(result.Value);
        var processor = scope.ServiceProvider.GetRequiredService<IOrderFulfillmentService>();
        await processor.FulfillOrderAsync(message.OrderId, ct);
    }
}
```

### 5. Per-Tenant Authentication Schemes & Dynamic Cookies

Isolate cookie authentication sessions across different tenant subdomains to prevent session cross-contamination.

```csharp
using EricksonLopez.MultiTenancy.Authentication;

builder.Services.AddPerTenantAuthentication<TenantInfo>();
builder.Services.AddScoped<TenantCookieAuthenticationEvents<TenantInfo>>();

builder.Services.AddAuthentication(options =>
{
    options.DefaultScheme = "TenantCookieScheme";
})
.AddCookie("TenantCookieScheme", options =>
{
    options.EventsType = typeof(TenantCookieAuthenticationEvents<TenantInfo>);
});
```

### 6. Database-per-Tenant Dynamic Connection Routing

For hybrid architectures where certain tenants require dedicated physical SQLite databases while others share infrastructure.

```csharp
using System.Data.Common;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Sqlite;

public sealed class TenantDatabaseRouter
{
    private readonly ISqliteTenantConnectionFactory _connectionFactory;
    private readonly ITenantContext _tenantContext;

    public TenantDatabaseRouter(ISqliteTenantConnectionFactory connectionFactory, ITenantContext tenantContext)
    {
        _connectionFactory = connectionFactory;
        _tenantContext = tenantContext;
    }

    public async Task<DbConnection> GetTenantDatabaseConnectionAsync(CancellationToken ct = default)
    {
        var tenant = _tenantContext.RequiredTenant;
        var connectionString = _connectionFactory.BuildConnectionString(tenant);
        DbConnection connection = _connectionFactory.CreateConnection(tenant);
        await connection.OpenAsync(ct);
        return connection;
    }
}
```

---

## 🔌 Configuration & Integrations

### ASP.NET Core & Minimal APIs

Integrate into ASP.NET Core request pipelines with built-in endpoint security filters.

```csharp
var app = builder.Build();

// 1. Resolution middleware must run after Authentication to access User Claims
app.UseAuthentication();
app.UseMultiTenancy();
app.UseAuthorization();

// 2. Secure endpoint groups with .RequireTenant()
var tenantGroup = app.MapGroup("/api/v1/workspaces")
    .RequireTenant();

tenantGroup.MapGet("/", (ITenantContext context) =>
{
    return Results.Ok(new { Tenant = context.RequiredTenant });
});
```

### OpenTelemetry Tracing & Metrics

Enrich distributed traces via `ITenantTraceEnricher` / `TenantActivitySource`, record low-cardinality resolution metrics (`TenantMetrics`), and optionally propagate `tenant.id` across trusted internal boundaries via explicit `activity.SetTenantBaggage(tenantId)` (disabled by default to prevent third-party outbound `HttpClient` exfiltration).

```csharp
using EricksonLopez.MultiTenancy.OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

builder.Services.AddMultiTenancyOpenTelemetry();

builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing
        .AddSource(TenantActivitySource.ActivitySourceName)
        .AddAspNetCoreInstrumentation())
    .WithMetrics(metrics => metrics
        .AddMeter(TenantMetrics.MeterName));
```

> **Telemetry Version Note:** `TenantActivitySource`, `TenantMetrics` (`MeterVersion`), and `TenantResolutionMiddleware` emit instrumentation schema version `"3.1.0"` (preserved as a compile-time ABI constant across `3.0.0` packages).

### Multi-Tenancy Health Checks

Verify store connectivity and tenant resolution health during application startup.

```csharp
using EricksonLopez.MultiTenancy;

builder.Services.AddMultiTenancyHealthCheck(options =>
{
    options.IncludeDiagnosticData = true;
    options.StoreProbe = async (store, ct) =>
    {
        var probeResult = await store.GetTenantAsync(SeedTenants.AcmeId, ct);
        return probeResult.IsSuccess;
    };
});

builder.Services.AddHealthChecks();
```

### Caching & Tenant Store Strategies

Mitigate database lookups during resolution by wrapping underlying stores with memory caching.

```csharp
using System;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.PostgreSql;
using EricksonLopez.MultiTenancy.Stores;

// 1. Register base database store and IMemoryCache dependency
builder.Services.AddMemoryCache();
builder.Services.AddPostgreSqlTenantStore<TenantInfo>(connectionString);

// 2. Wrap with thread-safe IMemoryCache decorator
builder.Services.AddCachedTenantStore<TenantInfo>(options =>
{
    options.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1);
    options.SlidingExpiration = TimeSpan.FromMinutes(15);
});
```

### Roslyn Diagnostic Analyzers Reference

`EricksonLopez.MultiTenancy.Analyzers` evaluates code during compilation:

| Diagnostic ID | Severity | Category | Description | CodeFix Available |
|---|:---:|---|---|:---:|
| [**`ELMT001`**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/rules/elmt001.md) | **Warning** | Safety | Prohibits storing `ITenantContext` or `ITenantContextAccessor` in `static` fields. | ✅ (Remove Static Modifier) |
| [**`ELMT002`**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/rules/elmt002.md) | **Warning** | Safety | Prohibits injecting Scoped `ITenantContext` into `Singleton` lifetime services. | ❌ (Manual Refactor) |
| [**`ELMT003`**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/rules/elmt003.md) | **Warning** | Security | Warns when Dapper queries are executed without explicit tenant parameter helpers. | ✅ (Auto Parameterize) |
| [**`ELMT004`**](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/rules/elmt004.md) | **Warning** | Security | Prohibits using database superuser credentials (`postgres`, `sa`, `root`) in connection strings. | ❌ (Manual Refactor) |

### Organization Hierarchy Interfaces

For enterprise SaaS applications that model multi-dimensional organizational structures, the Abstractions package provides a hierarchy of context interfaces:

```csharp
using EricksonLopez.MultiTenancy;

// IBranchContext — operational location / physical branch context
public interface IBranchContext
{
    Guid? BranchId { get; }
    IReadOnlyList<Guid> AllowedBranchIds { get; }
    bool AllBranchesAllowed { get; }
}

// ICompanyContext — legal entity / company context
public interface ICompanyContext
{
    Guid? CompanyId { get; }
    bool HasCompanyContext { get; } // true when CompanyId is assigned and non-empty
}

// IOrganizationContext — combines ITenantContext + ICompanyContext + IBranchContext
public interface IOrganizationContext : ITenantContext, ICompanyContext, IBranchContext { }
```

Use `OrganizationDapperExtensions` (from `EricksonLopez.MultiTenancy.Dapper`) for Dapper query parameterization across all organizational dimensions:

```csharp
// Add company and branch parameters alongside TenantId
var parameters = new DynamicParameters();
parameters.WithTenant(tenantContext);
parameters.WithCompany(organizationContext);
parameters.WithBranch(organizationContext);
```

### Cross-Tenant Platform Admin Context

`IPlatformAdminContext` provides an explicit, non-nullable bypass contract for platform-level administrative operations that must span tenant boundaries without manipulating the ambient `ITenantContext`:

```csharp
using EricksonLopez.MultiTenancy;

// Inject IPlatformAdminContext — only valid when IsPlatformAdmin is true
public class PlatformAdminReportingService
{
    private readonly IPlatformAdminContext _adminContext;

    public PlatformAdminReportingService(IPlatformAdminContext adminContext)
    {
        _adminContext = adminContext;
    }

    public async Task GenerateCrossOrganizationReportAsync(CancellationToken ct)
    {
        if (!_adminContext.IsPlatformAdmin)
            throw new UnauthorizedAccessException("Platform admin context required.");

        // Safe to query across tenants here
    }
}
```

### HTTP Remote Tenant Store

`HttpRemoteTenantStore<TTenant>` fetches tenant metadata from a remote HTTP catalog service in microservice architectures:

```csharp
using System;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Stores;

builder.Services.AddHttpRemoteTenantStore<TenantInfo>(options =>
{
    options.BaseAddress = new Uri("https://tenant-catalog.internal/");
    options.Timeout = TimeSpan.FromSeconds(5);
    options.EndpointTemplate = "/api/tenants/{0}"; // optional, this is the default
});

// Typically combined with CachedTenantStore (requires IMemoryCache) to avoid per-request HTTP calls:
builder.Services.AddMemoryCache();
builder.Services.AddCachedTenantStore<TenantInfo>(options =>
{
    options.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
});
```

---

## 🧪 Testing & Quality

### Testing Primitives & Doubles

The `EricksonLopez.MultiTenancy.Testing` package provides pre-configured fakes:

- `FakeTenantStore<TTenant>`: In-memory store double for unit testing lookups.
- `FakeTenantResolutionStrategy`: Configurable strategy double to simulate header, route, or JWT resolution.
- `TenantContextBuilder`: Fluent builder for creating populated `ITenantContext` instances without mock libraries.
- `FakeDbInfrastructure`: In-memory ADO.NET connection and transaction doubles.

### Unit & Integration Test Example

```csharp
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Testing;
using Xunit;

public sealed class CustomerServiceTests
{
    [Fact]
    public async Task GetCustomerAsync_WhenTenantIsActive_ReturnsScopedCustomer()
    {
        // 1. Arrange: Build test doubles
        var tenantId = TenantId.NewId();
        var tenantContext = new TenantContextBuilder()
            .WithId(tenantId)
            .WithName("test-tenant")
            .WithActive(true)
            .BuildContext();

        var fakeDb = new FakeDbConnection();
        var sut = new CustomerService(tenantContext, fakeDb);

        // 2. Act
        var result = await sut.GetCustomerAsync(Guid.NewGuid());

        // 3. Assert
        Assert.NotNull(result);
        Assert.Equal(tenantId, sut.CurrentTenantId);
    }
}
```

### Architectural Boundary Verification

The solution includes an automated architectural test suite (`EricksonLopez.MultiTenancy.ArchitectureTests`) powered by **ArchUnitNET** and **BCL `System.Reflection`**:

- Verifies that `Abstractions` does not reference database drivers (`Npgsql`, `Microsoft.Data.SqlClient`).
- Ensures `ITenantContextAccessor` is never registered as a Singleton.
- Guarantees Native AOT rules (no unannotated reflection in pipeline handlers).

### Quality Gate & Mutation Testing Metrics

| Metric | Target | Verified Status | Quality Gate |
|---|:---:|:---:|:---:|
| **Line Coverage** | **100.00%** | **100.00%** (16/16 packages) | Required on all PRs |
| **Branch Coverage** | **100.00%** | **100.00%** (16/16 packages) | Required on all PRs |
| **Method Coverage** | **100.00%** | **100.00%** (16/16 packages) | Required on all PRs |
| **Stryker Mutation Score** | **≥ 95.00%** | **96.47%** (`16/16 ≥ 95.19%`; `high: 100`) | Verified in `publish.yml` |
| **Native AOT Smoke Test** | **100% Pass** | **100% Pass** (`AotSmokeTest`) | Required in CI |

---

## ⚡ Performance Benchmarks

> **Environment:** BenchmarkDotNet v0.15.8, Windows 11, AMD Ryzen 7 9800X3D 4.70 GHz (8 logical/physical cores), `.NET 10.0.14`, X64 RyuJIT `x86-64-v4` (`ShortRun`). See [`docs/benchmark-results.md`](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/benchmark-results.md) for the full report.

### Primary Operations Benchmark

Comparison of `EricksonLopez.MultiTenancy` against conventional ambient dictionary and reflection-based multitenancy models:

| Method | Mean | Allocated | Zero-Alloc Gate |
|---|---:|---:|:---:|
| `EricksonLopez_StronglyTypedId_Create` | **1.22 ns** | **0 B** | ✅ `0 B` |
| `EricksonLopez_ScopedAccessor_GetContext` | **0.17 ns** | **0 B** | ✅ `0 B` |
| `EricksonLopez_TenantId_StructEquality` | **0.01 ns** | **0 B** | ✅ `0 B` |
| `Conventional_AmbientAsyncLocal_DictionaryLookup` | 5.28 ns | 0 B | — |
| `Conventional_ConcurrentDictionary_CacheLookup` | 3.43 ns | 0 B | — |
| `Conventional_Regex_SubdomainExtraction` | 73.11 ns | 432 B | — |
| `Conventional_String_Boxing_And_Concatenation` | 37.10 ns | 232 B | — |

### Multi-Strategy Resolution & Conflict Detection

Execution timings for single vs multi-strategy resolution chains:

| Method | Mean | Allocated | Zero-Alloc Gate |
|---|---:|---:|:---:|
| `SingleStrategy_Header_Resolve` | **57.78 ns** | **0 B** | ✅ `0 B` |
| `SingleStrategy_Claim_Resolve` | 51.77 ns | 80 B | — |
| `SingleStrategy_BasePath_Resolve` | **201.25 ns** | **0 B** | ✅ `0 B` |
| `MultiStrategy_Sequential_Fallback` | 375.05 ns | 512 B | — |
| `MultiStrategy_FailClosed_ConflictDetection` | 375.16 ns | 512 B | — |

### Relational Database Session & Parameter Injection

Overhead of setting up Row Level Security and Dapper parameters:

| Method | Mean | Allocated |
|---|---:|---:|
| `Create_TenantParameters_Extension` | **38.05 ns** | 504 B |
| `WithTenant_Existing_Parameters` | 56.72 ns | 616 B |
| `Dapper_CreateTenantParameters` | 36.65 ns | 504 B |
| `Dapper_WithTenant_Extension` | 78.20 ns | 736 B |
| `PostgreSql_SetLocal_RlsContext` | 112.68 ns | 496 B |
| `SqlServer_SetSessionContext` | 66.05 ns | 424 B |

---

## 🌐 Compatibility & Technical Matrix

### Framework & Compilation Target Matrix

| Package | .NET 10.0 LTS | NativeAOT | Trimmable | SNK Signed |
|---|:---:|:---:|:---:|:---:|
| `EricksonLopez.MultiTenancy.Abstractions` | ✅ | ✅ | ✅ | ✅ |
| `EricksonLopez.MultiTenancy` (Core) | ✅ | ✅ | ✅ | ✅ |
| `EricksonLopez.MultiTenancy.Analyzers` | `netstandard2.0` | N/A (Compile-Time) | N/A | ✅ |
| `EricksonLopez.MultiTenancy.AspNetCore` | ✅ | ✅ | ✅ | ✅ |
| `EricksonLopez.MultiTenancy.Authentication` | ✅ | ✅ | ✅ | ✅ |
| `EricksonLopez.MultiTenancy.Caching` | ✅ | ✅ | ✅ | ✅ |
| `EricksonLopez.MultiTenancy.Configuration` | ✅ | ✅ | ✅ | ✅ |
| `EricksonLopez.MultiTenancy.Dapper` | ✅ | ✅¹ | ✅¹ | ✅ |
| `EricksonLopez.MultiTenancy.PostgreSql` | ✅ | ✅¹ | ✅¹ | ✅ |
| `EricksonLopez.MultiTenancy.SqlServer` | ✅ | ❌² | ❌² | ✅ |
| `EricksonLopez.MultiTenancy.MySql` | ✅ | ✅ | ✅ | ✅ |
| `EricksonLopez.MultiTenancy.MariaDb` | ✅ | ✅ | ✅ | ✅ |
| `EricksonLopez.MultiTenancy.Oracle` | ✅ | ❌² | ❌² | ✅ |
| `EricksonLopez.MultiTenancy.Sqlite` | ✅ | ✅ | ✅ | ✅ |
| `EricksonLopez.MultiTenancy.OpenTelemetry` | ✅ | ✅ | ✅ | ✅ |
| `EricksonLopez.MultiTenancy.Testing` | ✅ | ✅ | ✅ | ✅ |

> **Target Frameworks & Native AOT Notes:**
> - All 15 runtime packages target pure `.NET 10.0 LTS` (`net10.0`); `EricksonLopez.MultiTenancy.Analyzers` targets `netstandard2.0` for Roslyn IDE and compiler host compatibility.
> - ¹ **`EricksonLopez.MultiTenancy.Dapper` & `PostgreSql` (`EX-AOT-PARTIAL`):** Parameter builders (`CreateTenantParameters`, `WithTenant`, `WithOrganization`, `CreateMultiPlaneParameters`), `PostgreSqlTenantStore`, and `ExecuteMultiPlaneReadOnlyBatchAsync` are reflection-free and AOT-clean; applications publishing with `PublishAot=true` must pair vanilla Dapper query materialization (`QueryAsync<T>`) with **`Dapper.AOT`** (or explicit `DbDataReader` mappers) because `Dapper` uses `Reflection.Emit.DynamicMethod`.
> - ² **`SqlServer` & `Oracle` (`IsAotCompatible=false`):** Explicitly disabled due to upstream reflection/trimming limitations in `Microsoft.Data.SqlClient` and `Oracle.ManagedDataAccess.Core`.

### Relational Database Dialect Isolation Matrix

| Database Dialect | Database-Tier Enforcement Mechanism | Session Context Scoping | Pooled Connection Reset Guarantee |
|---|---|---|---|
| **PostgreSQL** | **Engine-native RLS** (`ENABLE` + `FORCE ROW LEVEL SECURITY`) + `SET LOCAL app.current_tenant_id` | **Engine-Native Transaction** (`SET LOCAL`) | ✅ Auto-cleared by PostgreSQL on `COMMIT` / `ROLLBACK` |
| **Microsoft SQL Server** | **Engine-native RLS** (`CREATE SECURITY POLICY` `FILTER` + `BLOCK`) + `sp_set_session_context` | **Wrapper-Reset Connection** (`TenantSessionTransaction`) | 🛡️ Reset to `NULL` on wrapper `Dispose` (severs socket on failure) |
| **Oracle Database** | **Engine-native VPD** (`DBMS_RLS.ADD_POLICY`) + `DBMS_SESSION.SET_IDENTIFIER` | **Wrapper-Reset Connection** (`OracleTenantSessionTransaction`) | 🛡️ Cleared via `DBMS_SESSION.CLEAR_IDENTIFIER` on `Dispose` (severs socket on failure) |
| **MySQL** | **View + `SQL SECURITY INVOKER` Function + `WITH CASCADED CHECK OPTION` + Triggers** (`@app_tenant_id`; *no native table RLS*) | **Wrapper-Reset Connection** (`MySqlTenantSessionTransaction`) | 🛡️ Reset to `NULL` on wrapper `Dispose` (severs socket on failure) |
| **MariaDB** | **View + `SQL SECURITY INVOKER` Function + `WITH CASCADED CHECK OPTION` + Triggers** (`@app_tenant_id`; *no native table RLS*) | **Wrapper-Reset Connection** (`MariaDbTenantSessionTransaction`) | 🛡️ Reset to `NULL` on wrapper `Dispose` (severs socket on failure) |
| **SQLite** | **Database-Per-Tenant File** (`ISqliteTenantConnectionFactory`) or `temp._current_tenant` | **Physical File / Wrapper-Reset Temp Table** | ✅ Isolated file per tenant or cleared on `SqliteTenantSessionTransaction` `Dispose` |

### HTTP Status Code & Security Error Mapping

| Scenario | HTTP Status Code | Problem Details `type` & `code` (`RFC 7807` / `RFC 9457`) | Action |
|---|:---:|---|---|
| Strategy Conflict Detected (ADR-008) | `409 Conflict` | `https://tools.ietf.org/html/rfc7807` (`code: "Tenant.ResolutionConflict"`) | Abort request immediately (throws `TenantResolutionConflictException` or writes Problem Details when `WriteProblemDetailsOnConflict = true`) |
| Missing Required Tenant | `401 Unauthorized` | `https://tools.ietf.org/html/rfc7807` (`code: "Tenant.Unresolved"`) | Reject unauthenticated/unresolved request when `RequireTenant = true` or `.RequireTenant()` |
| Tenant Inactive / Disabled | `403 Forbidden` | `https://tools.ietf.org/html/rfc7807` (`code: "Tenant.Inactive"`) | Reject access when `IsActive == false` and `RejectInactiveTenants = true` |
| Principal Claim Spoofing / Conflict / Untrusted Header | `403 Forbidden` | `https://tools.ietf.org/html/rfc7807` (`code: "Tenant.ConflictingClaims"` / `"Tenant.SpoofingDetected"` / `"Tenant.UntrustedHeader"`) | Fail closed and increment `multitenancy.security.spoofing_attempts` |
| Tenant Not Found in Store | `404 Not Found` | `https://tools.ietf.org/html/rfc7807` (`code: "Tenant.NotFound"`) | Terminate routing when `FailOnStoreMiss = true` |
| Tenant Store Infrastructure Failure | `503 Service Unavailable` | `https://tools.ietf.org/html/rfc7807` (`storeResult.Error.Code`) | Fail closed on `ErrorType.Failure` from `ITenantStore` |

> **Target Framework & Lifecycle Policy**: Pure `.NET 10` (`net10.0` Modern LTS) runtime floor with zero legacy polyfills — 13 of 15 runtime packages enforce `<IsAotCompatible>true</IsAotCompatible>` and `<EnableTrimAnalyzer>true</EnableTrimAnalyzer>` (`Dapper` and `PostgreSql` documented as `Partial` under `EX-AOT-PARTIAL`; `SqlServer` and `Oracle` explicitly set `IsAotCompatible=false` due to upstream driver reflection), alongside `.NET Standard 2.0` (`netstandard2.0`) exclusively for Roslyn analyzers.

---

## 🏛️ Architecture & Design Principles

### 4-Layer Defense-in-Depth Model

```mermaid
flowchart TD
    subgraph L1["Layer 1: Application Layer"]
        L1_App["Explicit SQL Parameters\nWHERE tenant_id = @TenantId"]
    end

    subgraph L2["Layer 2: Infrastructure Layer"]
        L2_Accessor["Scoped Write-Once Accessor\nITenantContext (No Static Leaks)"]
        L2_Dapper["Dapper Extension Helpers\nWithTenant(parameters)"]
    end

    subgraph L3["Layer 3: Transaction-Scoped Context"]
        L3_Txn["Atomic SET LOCAL app.current_tenant_id\nWithin Database Transaction"]
    end

    subgraph L4["Layer 4: Database Engine RLS"]
        L4_RLS["PostgreSQL FORCE ROW LEVEL SECURITY\nRESTRICTIVE USING & WITH CHECK"]
    end

    L1 --> L2
    L2 --> L3
    L3 --> L4
```

### Request Resolution Lifecycle Sequence

```mermaid
sequenceDiagram
    autonumber
    actor Client as HTTP Client
    participant MW as TenantResolutionMiddleware
    participant Strat as Resolution Strategies
    participant Store as ITenantStore
    participant Acc as ScopedTenantContextAccessor
    participant Endpoint as Minimal API / Controller

    Client->>MW: HTTP Request
    MW->>Strat: Execute Strategies (Claim > Host > Route > Header)
    Strat-->>MW: Candidate TenantId
    
    alt Strategy Conflict Detected
        MW-->>Client: HTTP 409 Conflict (ADR-008 Conflict) or throws TenantResolutionConflictException
    else Resolved TenantId
        MW->>Store: GetTenantAsync(tenantId)
        Store-->>MW: ITenantInfo (IsActive check)
        alt Inactive / Not Found
            MW-->>Client: HTTP 403 Forbidden / 404 Not Found
        else Active Tenant
            MW->>Acc: Set TenantContext (Write-Once)
            MW->>Endpoint: Next(HttpContext)
            Endpoint-->>Client: HTTP 200 OK Response
        end
    end
```

### Tenant Context Lifecycle State Machine

```mermaid
stateDiagram-v2
    [*] --> Unresolved : Request Initiated
    Unresolved --> Resolving : TenantResolutionMiddleware
    Resolving --> ConflictDetected : Conflicting Strategies
    ConflictDetected --> Terminated : HTTP 409 Conflict
    Resolving --> Resolved : Matching Candidate
    Resolved --> StoreLookup : ITenantStore.GetTenantAsync
    StoreLookup --> NotFound : Unknown TenantId
    NotFound --> Terminated : HTTP 404 Not Found
    StoreLookup --> Inactive : IsActive == false
    Inactive --> Terminated : HTTP 403 Forbidden
    StoreLookup --> Active : IsActive == true
    Active --> Initialized : Write ScopedTenantContextAccessor
    Initialized --> ExecutingPipeline : Endpoint Execution
    ExecutingPipeline --> [*] : Scope Disposal & Reset
```

### Package Layering & Dependency Hierarchy

```mermaid
flowchart TD
    Abstractions["EricksonLopez.MultiTenancy.Abstractions\n(Pure Contracts, TenantId & 5-Plane Model)"]
    
    Core["EricksonLopez.MultiTenancy\n(Core Engine, Stores, Scope Factory & Jobs)"]
    Analyzers["EricksonLopez.MultiTenancy.Analyzers\n(Standalone Roslyn Rules ELMT001-ELMT004)"]
    AspNetCore["EricksonLopez.MultiTenancy.AspNetCore\n(Middleware, Strategies & SignalR)"]
    Authentication["EricksonLopez.MultiTenancy.Authentication\n(Per-Tenant Auth & Cookie Events)"]
    Caching["EricksonLopez.MultiTenancy.Caching\n(IDistributedCache Tenant Decorator)"]
    Configuration["EricksonLopez.MultiTenancy.Configuration\n(IConfiguration Tenant Store)"]
    Dapper["EricksonLopez.MultiTenancy.Dapper\n(Explicit Parameter Builders)"]
    OpenTelemetry["EricksonLopez.MultiTenancy.OpenTelemetry\n(Tracing, Metrics & Opt-In Baggage)"]
    Testing["EricksonLopez.MultiTenancy.Testing\n(Test Doubles & Fake ADO.NET)"]
    
    PostgreSql["EricksonLopez.MultiTenancy.PostgreSql\n(PostgreSQL SET LOCAL RLS & Store)"]
    SqlServer["EricksonLopez.MultiTenancy.SqlServer\n(SQL Server SESSION_CONTEXT)"]
    MySql["EricksonLopez.MultiTenancy.MySql\n(MySQL Session Variables)"]
    MariaDb["EricksonLopez.MultiTenancy.MariaDb\n(MariaDB Session Variables)"]
    Oracle["EricksonLopez.MultiTenancy.Oracle\n(Oracle VPD Identifier)"]
    Sqlite["EricksonLopez.MultiTenancy.Sqlite\n(SQLite DB-Per-Tenant & Temp Table)"]

    Core --> Abstractions
    AspNetCore --> Core
    AspNetCore --> Abstractions
    Authentication --> AspNetCore
    Caching --> Abstractions
    Configuration --> Abstractions
    Dapper --> Abstractions
    OpenTelemetry --> Abstractions
    Testing --> Abstractions

    PostgreSql --> Abstractions
    SqlServer --> Abstractions
    MySql --> Abstractions
    MariaDb --> Abstractions
    Oracle --> Abstractions
    Sqlite --> Abstractions
```

### Tenant Isolation & RLS Invariant Boundaries

- **(a) Preconditions:** A valid non-empty `TenantId` (`TenantId.Empty` is rejected), an active tenant record (`IsActive == true`), an unprivileged database application role (non-superuser enforced by `ELMT004`), and an active `DbTransaction` when binding transaction-scoped database state.
- **(b) Consistency Boundary:** `ScopedTenantContextAccessor` is strictly **write-once per DI scope**; HTTP strategy evaluation is non-short-circuiting and fails closed on conflicting candidates (`ADR-008`); PostgreSQL `SET LOCAL` is **transaction-scoped** and auto-cleared on `COMMIT`/`ROLLBACK`; SQL Server/Oracle/MySQL/MariaDB wrapper transactions reset session context on `Dispose`/`DisposeAsync` and **sever the physical socket** if reset fails; `CachedTenantStore<TTenant>` provides bounded eventual consistency up to its configured TTL window (`ADR-D02`).
- **(c) Failure Model:** Expected store lookups return `Result<ITenantInfo>` (`ITenantStore.GetTenantAsync`) and span parsing returns `bool` (`TenantId.TryCreate`) without exception control flow; security boundary violations (`TenantResolutionConflictException` / `HTTP 409`, inactive tenant `HTTP 403`, missing required tenant `HTTP 401`, cache partitioning without tenant context) fail closed immediately.
- **(d) Temporal, TTL & Scope Lifetimes:** `CachedTenantStore<TTenant>` bounds stale deactivation windows via `AbsoluteExpirationRelativeToNow` / `SlidingExpiration`; lexical background/multi-plane scopes (`ITenantScopeFactory`, `IMultiPlaneContextAccessor`) prune parent-linked `ScopeNode` frames deterministically even under out-of-order disposal (`ADR-002`).
- **(e) Safety & Liveness Guarantees:** **Safety** — zero cross-tenant connection-pool bleed (socket severance on reset failure) and fail-closed `t:{tenantId:N}:{key}` distributed cache isolation. **Liveness** — bounded 64-stripe `SemaphoreSlim` stampede coalescing in `CachedTenantStore` and lock-free `Interlocked.CompareExchange` context publication.

---

## 🛡️ Best Practices & Anti-Patterns

| Scenario | ❌ Avoid | ✅ Recommended |
|---|---|---|
| **Context Storage** | Storing `ITenantContext` in `static` fields (`ELMT001`). | Injecting `ITenantContext` into Scoped constructors. |
| **Service Lifetime** | Injecting `ITenantContext` into `Singleton` services (`ELMT002`). | Registering services as `Scoped` or using `ITenantScopeFactory`. |
| **SQL Queries** | Omitting `@TenantId` parameter in Dapper queries (`ELMT003`). | Using `_tenantContext.CreateTenantParameters(...)`. |
| **Database Credentials** | Connecting as `postgres`, `sa`, `root`, or `sys` superuser (`ELMT004`). | Using least-privilege application roles bound by RLS / views. |
| **Database Isolation** | Using session-level `SET app.tenant_id = ...` (Leaks in pool). | Using transaction-scoped `SET LOCAL` inside transactions. |
| **Resolution Precedence** | Allowing HTTP headers (`X-Tenant-ID`) to override JWT claims. | Enforcing claims-first priority and failing closed on conflicts (ADR-008). |
| **Background Processing** | Sharing ambient `AsyncLocal` state across background threads. | Creating isolated scopes via `ITenantScopeFactory.CreateScope(tenant)`. |
| **Identifier Types** | Using un-typed `string tenantId` or `Guid?` nullable values. | Using immutable `TenantId` readonly record struct. |
| **Query Rewriting** | Dynamic regex or AST SQL string rewriting in request hot paths. | Writing explicit SQL with PostgreSQL RLS as database-tier enforcement. |

---

## ⚠️ Troubleshooting & Common Pitfalls

> [!CAUTION]
> Always ensure database connections connect using an unprivileged application role (e.g., `app_user`). Connecting as PostgreSQL `postgres` superuser bypasses RLS policies unless `FORCE ROW LEVEL SECURITY` is applied.

### 1. `TenantResolutionConflictException: Resolution conflict detected between strategies`
- **Symptom:** API returns **`HTTP 409 Conflict`** (when `WriteProblemDetailsOnConflict = true`) or throws `TenantResolutionConflictException` (when `false`) with an ADR-008 conflict message.
- **Root Cause:** Two configured strategies resolved conflicting tenant identifiers on the same request (e.g., JWT Claim was Tenant A, but `X-Tenant-ID` header was Tenant B).
- **Remediation:** Remove contradictory client headers. Claims always take precedence in authenticated contexts.

### 2. `InvalidOperationException: ITenantContextAccessor has already been set`
- **Symptom:** Exception thrown when setting `tenantContextAccessor.TenantContext = ...`.
- **Root Cause:** Attempting to mutate tenant context within an active request scope. `ScopedTenantContextAccessor` is write-once per scope.
- **Remediation:** Never overwrite active context. For background tasks targeting different tenants, create a new DI scope via `ITenantScopeFactory.CreateScope(targetTenant)`.

### 3. PostgreSQL Query Returns 0 Rows Unexpectedly
- **Symptom:** Queries execute without throwing errors but return empty datasets.
- **Root Cause:** PostgreSQL RLS is enabled on the table, but `SET LOCAL app.current_tenant_id` was not executed, causing `current_setting('app.current_tenant_id', true)` to return `NULL`.
- **Remediation:** Execute database operations within `connection.BeginTenantTransactionAsync(tenantContext)` referencing the active transaction wrapper.

### 4. Roslyn Diagnostic `ELMT002: Cannot inject Scoped ITenantContext into Singleton`
- **Symptom:** Build emits `ELMT002` diagnostic warning (or error under `TreatWarningsAsErrors=true`).
- **Root Cause:** A singleton service captures a scoped tenant context, creating a captive dependency.
- **Remediation:** Change the service lifetime to `Scoped` or inject `IServiceProvider` / `ITenantScopeFactory` to resolve the context on-demand.

---

## 🌐 Part of the EricksonLopez Ecosystem

**EricksonLopez.MultiTenancy** is an integral component of the Erickson Lopez enterprise .NET architectural ecosystem:

- 🧱 [**EricksonLopez.SharedKernel**](https://github.com/ericksonlopezf/dotnet-shared-kernel) — Foundational Domain Primitives, Specifications, and Domain Events for Clean Architecture.
- ⚡ [**EricksonLopez.Result**](https://github.com/ericksonlopezf/dotnet-result) — High-Performance Struct-Based Result Pattern and Railway-Oriented Programming.
- 🔍 [**EricksonLopez.Specification**](https://github.com/ericksonlopezf/dotnet-specification) — Composable, Native AOT-First Specification Pattern for Query & Validation.
- 🏢 **EricksonLopez.MultiTenancy** — Multi-Tenant Isolation, 5-Plane Context, and Database-Level RLS Enforcement *(this repository)*.
- 🔀 [**EricksonLopez.Mediator**](https://github.com/ericksonlopezf/dotnet-mediator) — Zero-Allocation Struct-Based In-Memory CQRS Mediator.
- 📜 [**EricksonLopez.Auditing**](https://github.com/ericksonlopezf/dotnet-auditing) — Native AOT Multi-Tenant Cryptographically Verifiable Audit Trail.

Explore the full ecosystem catalog at [ericksonlopez.dev](https://ericksonlopez.dev).

---

## 🤝 Contributing

We welcome community contributions. Please adhere to the following workflow for local development:

### 1. Prerequisites
- [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
- [Git](https://git-scm.com/).
- [Stryker.NET](https://stryker-mutator.io/docs/stryker-net/introduction/) (`dotnet tool install --global dotnet-stryker`).

### 2. Build & Verify Locally

```bash
# 1. Clone the repository
git clone https://github.com/ericksonlopezf/dotnet-multitenancy.git
cd dotnet-multitenancy

# 2. Build solution in Release configuration
dotnet build EricksonLopez.MultiTenancy.slnx --configuration Release

# 3. Run complete unit, integration, and architecture test suites
dotnet test EricksonLopez.MultiTenancy.slnx --configuration Release

# 4. Run mutation testing gate
dotnet stryker --config-file stryker-config.json
```

Please review the [Contributing Guidelines](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/CONTRIBUTING.md) and [Code of Conduct](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/CODE_OF_CONDUCT.md) prior to submitting Pull Requests.

---

## 📄 License

Distributed under the [MIT License](https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/LICENSE). Copyright © 2026 Erickson Lopez.
