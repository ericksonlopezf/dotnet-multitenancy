// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.IO;
using AwesomeAssertions;
using NSubstitute;
using Xunit;

namespace EricksonLopez.MultiTenancy.Sqlite.Tests;

public sealed class SqliteDirectoryCreationMutationTests
{
    [Fact]
    public void CreateConnection_FileBasedTemplateInMissingSubdirectory_CreatesTargetDirectoryOnDisk()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "el-mt-sqlite-" + Guid.NewGuid().ToString("N"));
        var nestedDir = Path.Combine(tempRoot, "tenants", "db");
        var template = $"Data Source={nestedDir}{Path.DirectorySeparatorChar}{{TenantId}}.db;";

        try
        {
            Directory.Exists(nestedDir).Should().BeFalse();

            var factory = new SqliteTenantConnectionFactory(template);
            var tenant = Substitute.For<ITenantInfo>();
            tenant.Id.Returns(new TenantId(Guid.Parse("11111111-2222-3333-4444-555555555555")));
            tenant.IsActive.Returns(true);
            tenant.ConnectionString.Returns((string?)null);

            using var conn = factory.CreateConnection(tenant);

            Directory.Exists(nestedDir).Should().BeTrue();
            conn.ConnectionString.Should().Contain("11111111-2222-3333-4444-555555555555.db");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void CreateConnection_InMemoryModeWithRelativeDirectoryName_DoesNotCreateDirectoryOnDisk()
    {
        var phantomDir = Path.Combine(Path.GetTempPath(), "el-mt-phantom-" + Guid.NewGuid().ToString("N"));
        var template = $"Data Source={phantomDir}{Path.DirectorySeparatorChar}{{TenantId}}.db;Mode=Memory;Cache=Shared;";

        try
        {
            var factory = new SqliteTenantConnectionFactory(template);
            var tenant = Substitute.For<ITenantInfo>();
            tenant.Id.Returns(new TenantId(Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")));
            tenant.IsActive.Returns(true);
            tenant.ConnectionString.Returns((string?)null);

            using var conn = factory.CreateConnection(tenant);

            Directory.Exists(phantomDir).Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(phantomDir))
            {
                Directory.Delete(phantomDir, recursive: true);
            }
        }
    }
}
