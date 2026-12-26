// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Dapper;
using EricksonLopez.MultiTenancy.PostgreSql;
using EricksonLopez.MultiTenancy.Testing;
using Xunit;

namespace EricksonLopez.MultiTenancy.PostgreSql.Tests;

public sealed class AdversarialPostgreSqlRlsTests
{
    private static readonly Guid TenantGuid = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly Guid CompanyGuid = Guid.Parse("66666666-7777-8888-9999-aaaaaaaaaaaa");

    private sealed class AdversarialOrgContext : IOrganizationContext
    {
        public ITenantInfo? Tenant { get; set; }
        public bool IsResolved => Tenant is not null && Tenant.Id.Value != Guid.Empty && Tenant.IsActive;
        public TenantResolutionSource Source => TenantResolutionSource.ExplicitScope;
        public Guid? CompanyId { get; set; }
        public Guid? BranchId { get; set; }
        public IReadOnlyList<Guid> AllowedBranchIds { get; set; } = [];
        public bool AllBranchesAllowed { get; set; }
    }

    private static (FakeDbConnection Connection, FakeDbTransaction Transaction, AdversarialOrgContext Context) CreateHarness(
        int branchCount,
        bool allBranchesAllowed = false)
    {
        var connection = new FakeDbConnection();
        var transaction = new FakeDbTransaction(connection, IsolationLevel.ReadCommitted);
        var branches = Enumerable.Range(0, branchCount).Select(_ => Guid.NewGuid()).ToList();

        var context = new AdversarialOrgContext
        {
            Tenant = new TenantInfo(new TenantId(TenantGuid), "AdversarialTenant"),
            CompanyId = CompanyGuid,
            AllowedBranchIds = branches,
            AllBranchesAllowed = allBranchesAllowed
        };

        return (connection, transaction, context);
    }

    [Fact]
    public async Task HierarchyBoundary_199Branches_WithoutFallback_SucceedsWithDirectGuc()
    {
        var (connection, transaction, context) = CreateHarness(199);
        var options = new OrganizationRlsOptions
        {
            EnableTemporaryTableFallback = false,
            MaxAllowedBranchIds = 200
        };

        await connection.SetOrganizationRlsContextAsync(transaction, context, options);

        var branchCmd = connection.Commands.Single(c => c.CommandText.Contains("current_branch_ids"));
        var serializedBranches = branchCmd.Parameters["BranchIds"].Value?.ToString();
        serializedBranches.Should().NotBeNull();
        serializedBranches!.Split(',').Length.Should().Be(199);
        connection.Commands.Should().NotContain(c => c.CommandText.Contains("CREATE TEMP TABLE"));
    }

    [Fact]
    public async Task HierarchyBoundary_199Branches_WithFallbackEnabled_DoesNotTriggerFallback()
    {
        var (connection, transaction, context) = CreateHarness(199);
        var options = new OrganizationRlsOptions
        {
            EnableTemporaryTableFallback = true,
            MaxAllowedBranchIds = 200
        };

        await connection.SetOrganizationRlsContextAsync(transaction, context, options);

        connection.Commands.Should().Contain(c => c.CommandText.Contains("current_branch_ids"));
        connection.Commands.Should().NotContain(c => c.CommandText.Contains("CREATE TEMP TABLE"));
        connection.Commands.Single(c => c.CommandText.Contains("app.using_branch_temp_table")).Parameters["UsingTempTable"].Value.Should().Be("false");
    }

    [Fact]
    public async Task HierarchyBoundary_Exactly200Branches_WithoutFallback_SucceedsAtExactThreshold()
    {
        var (connection, transaction, context) = CreateHarness(200);
        var options = new OrganizationRlsOptions
        {
            EnableTemporaryTableFallback = false,
            MaxAllowedBranchIds = 200
        };

        await connection.SetOrganizationRlsContextAsync(transaction, context, options);

        var branchCmd = connection.Commands.Single(c => c.CommandText.Contains("current_branch_ids"));
        var serializedBranches = branchCmd.Parameters["BranchIds"].Value?.ToString();
        serializedBranches.Should().NotBeNull();
        serializedBranches!.Split(',').Length.Should().Be(200);
        connection.Commands.Should().NotContain(c => c.CommandText.Contains("CREATE TEMP TABLE"));
    }

    [Fact]
    public async Task HierarchyBoundary_Exactly200Branches_WithFallbackEnabled_DoesNotTriggerFallbackAtExactThreshold()
    {
        var (connection, transaction, context) = CreateHarness(200);
        var options = new OrganizationRlsOptions
        {
            EnableTemporaryTableFallback = true,
            MaxAllowedBranchIds = 200
        };

        await connection.SetOrganizationRlsContextAsync(transaction, context, options);

        connection.Commands.Should().Contain(c => c.CommandText.Contains("current_branch_ids"));
        connection.Commands.Should().NotContain(c => c.CommandText.Contains("CREATE TEMP TABLE"));
        connection.Commands.Single(c => c.CommandText.Contains("app.using_branch_temp_table")).Parameters["UsingTempTable"].Value.Should().Be("false");
    }

    [Fact]
    public async Task HierarchyBoundary_201Branches_WithoutFallback_ThrowsInvalidOperationException()
    {
        var (connection, transaction, context) = CreateHarness(201);
        var options = new OrganizationRlsOptions
        {
            EnableTemporaryTableFallback = false,
            MaxAllowedBranchIds = 200
        };

        var act = () => connection.SetOrganizationRlsContextAsync(transaction, context, options);

        var ex = await act.Should().ThrowAsync<InvalidOperationException>();
        ex.Which.Message.Should().Contain("exceeds the safe PostgreSQL GUC limit of 200");
    }

    [Fact]
    public async Task HierarchyBoundary_201Branches_WithFallbackEnabled_CreatesAndPopulatesTempTable()
    {
        var (connection, transaction, context) = CreateHarness(201);
        var options = new OrganizationRlsOptions
        {
            EnableTemporaryTableFallback = true,
            MaxAllowedBranchIds = 200
        };

        await connection.SetOrganizationRlsContextAsync(transaction, context, options);

        connection.Commands.Single(c => c.CommandText.Contains("current_branch_ids")).Parameters["BranchIds"].Value.Should().Be(string.Empty);
        connection.Commands.Should().Contain(c => c.CommandText.Contains("CREATE TEMP TABLE IF NOT EXISTS temp_allowed_branches (branch_id uuid NOT NULL PRIMARY KEY) ON COMMIT DROP"));
        connection.Commands.Should().Contain(c => c.CommandText == "DELETE FROM temp_allowed_branches;");
        var insertCmd = connection.Commands.Single(c => c.CommandText.Contains("INSERT INTO temp_allowed_branches"));
        insertCmd.CommandText.Should().Be("INSERT INTO temp_allowed_branches (branch_id) SELECT unnest(@BranchIds::uuid[]) ON CONFLICT DO NOTHING");
        insertCmd.CommandText.Should().NotContain("@BranchIds1");
        insertCmd.Parameters.Count.Should().Be(1);
        var branchParam = insertCmd.Parameters["BranchIds"].Value as string;
        branchParam.Should().NotBeNull();
        branchParam.Should().StartWith("{").And.EndWith("}");
        branchParam!.Trim('{', '}').Split(',').Length.Should().Be(201);
        connection.Commands.Should().Contain(c => c.CommandText.Contains("SELECT set_config('app.using_branch_temp_table', 'true', true)"));
    }

    [Fact]
    public async Task HierarchyBoundary_500Branches_WithoutFallback_ThrowsInvalidOperationException()
    {
        var (connection, transaction, context) = CreateHarness(500);
        var options = new OrganizationRlsOptions
        {
            EnableTemporaryTableFallback = false,
            MaxAllowedBranchIds = 200
        };

        var act = () => connection.SetOrganizationRlsContextAsync(transaction, context, options);

        var ex = await act.Should().ThrowAsync<InvalidOperationException>();
        ex.Which.Message.Should().Contain("exceeds the safe PostgreSQL GUC limit of 200");
    }

    [Fact]
    public async Task HierarchyBoundary_500Branches_WithFallbackEnabled_CreatesAndPopulatesTempTableWithAll500()
    {
        var (connection, transaction, context) = CreateHarness(500);
        var options = new OrganizationRlsOptions
        {
            EnableTemporaryTableFallback = true,
            MaxAllowedBranchIds = 200
        };

        await connection.SetOrganizationRlsContextAsync(transaction, context, options);

        connection.Commands.Single(c => c.CommandText.Contains("current_branch_ids")).Parameters["BranchIds"].Value.Should().Be(string.Empty);
        var insertCmd = connection.Commands.Single(c => c.CommandText.Contains("INSERT INTO temp_allowed_branches"));
        insertCmd.CommandText.Should().Be("INSERT INTO temp_allowed_branches (branch_id) SELECT unnest(@BranchIds::uuid[]) ON CONFLICT DO NOTHING");
        insertCmd.CommandText.Should().NotContain("@BranchIds1");
        insertCmd.Parameters.Count.Should().Be(1);
        var branchParam = insertCmd.Parameters["BranchIds"].Value as string;
        branchParam.Should().NotBeNull();
        branchParam.Should().StartWith("{").And.EndWith("}");
        branchParam!.Trim('{', '}').Split(',').Length.Should().Be(500);
        connection.Commands.Should().Contain(c => c.CommandText.Contains("app.using_branch_temp_table"));
    }

    [Fact]
    public async Task HierarchyBoundary_1000Branches_WithFallbackEnabled_CreatesAndPopulatesTempTableWithAll1000()
    {
        var (connection, transaction, context) = CreateHarness(1000);
        var options = new OrganizationRlsOptions
        {
            EnableTemporaryTableFallback = true,
            MaxAllowedBranchIds = 200
        };

        await connection.SetOrganizationRlsContextAsync(transaction, context, options);

        connection.Commands.Single(c => c.CommandText.Contains("current_branch_ids")).Parameters["BranchIds"].Value.Should().Be(string.Empty);
        var insertCmd = connection.Commands.Single(c => c.CommandText.Contains("INSERT INTO temp_allowed_branches"));
        insertCmd.CommandText.Should().Be("INSERT INTO temp_allowed_branches (branch_id) SELECT unnest(@BranchIds::uuid[]) ON CONFLICT DO NOTHING");
        insertCmd.CommandText.Should().NotContain("@BranchIds1");
        insertCmd.Parameters.Count.Should().Be(1);
        var branchParam = insertCmd.Parameters["BranchIds"].Value as string;
        branchParam.Should().NotBeNull();
        branchParam.Should().StartWith("{").And.EndWith("}");
        branchParam!.Trim('{', '}').Split(',').Length.Should().Be(1000);
        connection.Commands.Should().Contain(c => c.CommandText.Contains("app.using_branch_temp_table"));
    }

    [Fact]
    public async Task HierarchyBypass_1000Branches_AllBranchesAllowedTrue_BypassesGuardCompletely()
    {
        var (connection, transaction, context) = CreateHarness(1000, allBranchesAllowed: true);
        var options = new OrganizationRlsOptions
        {
            EnableTemporaryTableFallback = false,
            MaxAllowedBranchIds = 200
        };

        await connection.SetOrganizationRlsContextAsync(transaction, context, options);

        var allBranchesCmd = connection.Commands.Single(c => c.CommandText.Contains("all_branches_allowed"));
        allBranchesCmd.Parameters["AllBranches"].Value.Should().Be("true");
        connection.Commands.Single(c => c.CommandText.Contains("current_branch_ids")).Parameters["BranchIds"].Value.Should().Be(string.Empty);
        connection.Commands.Should().NotContain(c => c.CommandText.Contains("CREATE TEMP TABLE"));
    }

    [Theory]
    [InlineData("temp; DROP TABLE users;--")]
    [InlineData("temp' OR 1=1--")]
    [InlineData("\"temp_branches\"")]
    [InlineData("'temp_branches'")]
    [InlineData("temp branches")]
    [InlineData("temp;TRUNCATE TABLE users;")]
    [InlineData("--comment")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("temp$table")]
    [InlineData("temp#table")]
    [InlineData("temp/table")]
    [InlineData("temp\\table")]
    [InlineData("temp`table")]
    public async Task SqlInjectionSafety_MaliciousTemporaryTableName_ThrowsArgumentException(string maliciousName)
    {
        var (connection, transaction, context) = CreateHarness(201);
        var options = new OrganizationRlsOptions
        {
            EnableTemporaryTableFallback = true,
            MaxAllowedBranchIds = 200,
            TemporaryBranchTableName = maliciousName
        };

        var act = () => connection.SetOrganizationRlsContextAsync(transaction, context, options);

        var ex = await act.Should().ThrowAsync<ArgumentException>();
        ex.Which.ParamName.Should().Be("name");
        ex.Which.Message.Should().Contain("Invalid session variable name");
    }

    [Theory]
    [InlineData("app.using; DROP TABLE users;--")]
    [InlineData("'bad_var'")]
    [InlineData("\"bad_var\"")]
    [InlineData("bad var")]
    [InlineData("bad--var")]
    public async Task SqlInjectionSafety_MaliciousUsingBranchTempTableSessionVariable_ThrowsArgumentException(string maliciousVar)
    {
        var (connection, transaction, context) = CreateHarness(201);
        var options = new OrganizationRlsOptions
        {
            EnableTemporaryTableFallback = true,
            MaxAllowedBranchIds = 200,
            UsingBranchTempTableSessionVariable = maliciousVar
        };

        var act = () => connection.SetOrganizationRlsContextAsync(transaction, context, options);

        var ex = await act.Should().ThrowAsync<ArgumentException>();
        ex.Which.ParamName.Should().Be("name");
        ex.Which.Message.Should().Contain("Invalid session variable name");
    }

    [Fact]
    public async Task HierarchyBoundary_5000Branches_WithFallbackEnabled_CreatesAndPopulatesTempTableWithAll5000()
    {
        var (connection, transaction, context) = CreateHarness(5000);
        var options = new OrganizationRlsOptions
        {
            EnableTemporaryTableFallback = true,
            MaxAllowedBranchIds = 200
        };

        await connection.SetOrganizationRlsContextAsync(transaction, context, options);

        connection.Commands.Single(c => c.CommandText.Contains("current_branch_ids")).Parameters["BranchIds"].Value.Should().Be(string.Empty);
        var insertCmd = connection.Commands.Single(c => c.CommandText.Contains("INSERT INTO temp_allowed_branches"));
        insertCmd.CommandText.Should().Be("INSERT INTO temp_allowed_branches (branch_id) SELECT unnest(@BranchIds::uuid[]) ON CONFLICT DO NOTHING");
        insertCmd.CommandText.Should().NotContain("@BranchIds1");
        insertCmd.Parameters.Count.Should().Be(1);
        var branchParam = insertCmd.Parameters["BranchIds"].Value as string;
        branchParam.Should().NotBeNull();
        branchParam.Should().StartWith("{").And.EndWith("}");
        var branchList = branchParam!.Trim('{', '}').Split(',');
        branchList.Length.Should().Be(5000);
        foreach (var guidStr in branchList)
        {
            Guid.TryParse(guidStr, out _).Should().BeTrue();
        }
        connection.Commands.Should().Contain(c => c.CommandText.Contains("app.using_branch_temp_table"));
    }

    [Theory]
    [InlineData(201)]
    [InlineData(500)]
    [InlineData(1000)]
    [InlineData(5000)]
    public async Task HierarchyBoundary_InvarianceAcrossScales_VerifiesCommandTextAndParameterCountAreInvariant(int branchCount)
    {
        var (connection, transaction, context) = CreateHarness(branchCount);
        var options = new OrganizationRlsOptions
        {
            EnableTemporaryTableFallback = true,
            MaxAllowedBranchIds = 200
        };

        await connection.SetOrganizationRlsContextAsync(transaction, context, options);

        var insertCmd = connection.Commands.Single(c => c.CommandText.Contains("INSERT INTO temp_allowed_branches"));

        // 1. Invariance of CommandText across any scale
        insertCmd.CommandText.Should().Be("INSERT INTO temp_allowed_branches (branch_id) SELECT unnest(@BranchIds::uuid[]) ON CONFLICT DO NOTHING");
        insertCmd.CommandText.Should().NotContain("@BranchIds1");
        insertCmd.CommandText.Should().NotMatchRegex(@"@BranchIds\d+");

        // 2. Invariance of Parameter count
        insertCmd.Parameters.Count.Should().Be(1);
        insertCmd.Parameters.Contains("BranchIds").Should().BeTrue();

        // 3. PostgreSQL array literal format: {guid,guid,...}
        var rawValue = insertCmd.Parameters["BranchIds"].Value as string;
        rawValue.Should().NotBeNull();
        rawValue.Should().StartWith("{").And.EndWith("}");
        var elements = rawValue!.Substring(1, rawValue.Length - 2).Split(',');
        elements.Length.Should().Be(branchCount);
    }

    [Fact]
    public async Task HierarchyBoundary_EmptyAllowedBranchIds_WithFallbackEnabled_DoesNotTriggerFallbackOrGuc()
    {
        var (connection, transaction, context) = CreateHarness(0);
        var options = new OrganizationRlsOptions
        {
            EnableTemporaryTableFallback = true,
            MaxAllowedBranchIds = 200
        };

        await connection.SetOrganizationRlsContextAsync(transaction, context, options);

        // Fallback temp table is not created and branch GUC / temp-table flag are explicitly scrubbed when allowed branch list is empty
        connection.Commands.Should().NotContain(c => c.CommandText.Contains("CREATE TEMP TABLE"));
        connection.Commands.Single(c => c.CommandText.Contains("current_branch_ids")).Parameters["BranchIds"].Value.Should().Be(string.Empty);
        connection.Commands.Single(c => c.CommandText.Contains("app.using_branch_temp_table")).Parameters["UsingTempTable"].Value.Should().Be("false");

        // But tenant, company, and all_branches (false) are set
        connection.Commands.Should().Contain(c => c.CommandText.Contains("app.current_tenant_id"));
        var allBranchesCmd = connection.Commands.Single(c => c.CommandText.Contains("app.all_branches_allowed"));
        allBranchesCmd.Parameters["AllBranches"].Value.Should().Be("false");
    }

    [Fact]
    public async Task HierarchyBoundary_DuplicateBranchIds_WithFallbackEnabled_GeneratesValidArrayLiteral()
    {
        var duplicateGuid = Guid.NewGuid();
        var branches = Enumerable.Range(0, 250).Select(_ => duplicateGuid).ToList();
        var connection = new FakeDbConnection();
        var transaction = new FakeDbTransaction(connection, IsolationLevel.ReadCommitted);
        var context = new AdversarialOrgContext
        {
            Tenant = new TenantInfo(new TenantId(TenantGuid), "AdversarialTenant"),
            CompanyId = CompanyGuid,
            AllowedBranchIds = branches,
            AllBranchesAllowed = false
        };

        var options = new OrganizationRlsOptions
        {
            EnableTemporaryTableFallback = true,
            MaxAllowedBranchIds = 200
        };

        await connection.SetOrganizationRlsContextAsync(transaction, context, options);

        var insertCmd = connection.Commands.Single(c => c.CommandText.Contains("INSERT INTO temp_allowed_branches"));
        insertCmd.CommandText.Should().Be("INSERT INTO temp_allowed_branches (branch_id) SELECT unnest(@BranchIds::uuid[]) ON CONFLICT DO NOTHING");
        insertCmd.Parameters.Count.Should().Be(1);
        var branchParam = insertCmd.Parameters["BranchIds"].Value as string;
        branchParam.Should().NotBeNull();
        branchParam!.Trim('{', '}').Split(',').Length.Should().Be(250);
    }

    [Fact]
    public async Task DapperParameterExpansion_EmpiricalVerification_StringLiteralVersusEnumerableExpansion()
    {
        // Oracle demonstration: verify how Dapper behaves when given string literal vs array
        var conn1 = new FakeDbConnection();
        var tx1 = new FakeDbTransaction(conn1, IsolationLevel.ReadCommitted);

        var stringLiteral = $"{{{Guid.NewGuid()},{Guid.NewGuid()}}}";
        await conn1.ExecuteAsync(
            new CommandDefinition(
                "INSERT INTO temp_allowed_branches (branch_id) SELECT unnest(@BranchIds::uuid[]) ON CONFLICT DO NOTHING",
                new { BranchIds = stringLiteral },
                transaction: tx1));

        // When passing string, Dapper leaves SQL unchanged and passes 1 parameter
        var cmd1 = conn1.Commands.Single();
        cmd1.CommandText.Should().Be("INSERT INTO temp_allowed_branches (branch_id) SELECT unnest(@BranchIds::uuid[]) ON CONFLICT DO NOTHING");
        cmd1.Parameters.Count.Should().Be(1);
        cmd1.Parameters.Contains("BranchIds").Should().BeTrue();

        // When passing Guid[], Dapper rewrites SQL to (@BranchIds1, @BranchIds2) and creates 2 parameters
        var conn2 = new FakeDbConnection();
        var tx2 = new FakeDbTransaction(conn2, IsolationLevel.ReadCommitted);
        var guidArray = new[] { Guid.NewGuid(), Guid.NewGuid() };
        await conn2.ExecuteAsync(
            new CommandDefinition(
                "INSERT INTO temp_allowed_branches (branch_id) SELECT unnest(@BranchIds::uuid[]) ON CONFLICT DO NOTHING",
                new { BranchIds = guidArray },
                transaction: tx2));

        var cmd2 = conn2.Commands.Single();
        cmd2.CommandText.Should().Be("INSERT INTO temp_allowed_branches (branch_id) SELECT unnest((@BranchIds1,@BranchIds2)::uuid[]) ON CONFLICT DO NOTHING");
        cmd2.Parameters.Count.Should().Be(2);
        cmd2.Parameters.Contains("BranchIds1").Should().BeTrue();
        cmd2.Parameters.Contains("BranchIds2").Should().BeTrue();
    }
}
