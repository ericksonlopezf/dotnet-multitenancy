// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public class ConfigurationTenantStoreTests
{
    private static readonly Guid AlphaGuid = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly TenantId AlphaTenantId = new(AlphaGuid);
    private static readonly Guid BetaGuid = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    private static readonly TenantId BetaTenantId = new(BetaGuid);
    private static readonly Guid MissingGuid = Guid.Parse("cccccccc-0000-0000-0000-000000000003");
    private static readonly TenantId MissingTenantId = new(MissingGuid);

    [Fact]
    public void MultiTenancyOptions_DefaultConstructor_HasEmptyTenantsList()
    {
        var options = new MultiTenancyOptions<TenantInfo>();
        options.Tenants.Should().NotBeNull();
        options.Tenants.Should().BeEmpty();

        var customList = new List<TenantInfo> { new(AlphaTenantId, "Alpha") };
        options.Tenants = customList;
        options.Tenants.Should().BeSameAs(customList);
    }

    [Fact]
    public void Constructor_NullOptionsMonitor_ThrowsArgumentNullException()
    {
        var act = () => new ConfigurationTenantStore<TenantInfo>(null!);
        act.Should().Throw<ArgumentNullException>().WithParameterName("optionsMonitor");
    }

    [Fact]
    public async Task GetTenantAsync_ExistingTenantId_ReturnsSuccess()
    {
        var optionsMonitor = Substitute.For<IOptionsMonitor<MultiTenancyOptions<TenantInfo>>>();
        optionsMonitor.CurrentValue.Returns(new MultiTenancyOptions<TenantInfo>
        {
            Tenants = new List<TenantInfo>
            {
                new(AlphaTenantId, "Alpha"),
                new(BetaTenantId, "Beta")
            }
        });

        var store = new ConfigurationTenantStore<TenantInfo>(optionsMonitor);
        var result = await store.GetTenantAsync(AlphaTenantId);

        result.IsSuccess.Should().BeTrue();
        result.Value.Id.Should().Be(AlphaTenantId);
        result.Value.Name.Should().Be("Alpha");
    }

    [Fact]
    public async Task GetTenantAsync_NonExistingTenantId_ReturnsFailure()
    {
        var optionsMonitor = Substitute.For<IOptionsMonitor<MultiTenancyOptions<TenantInfo>>>();
        optionsMonitor.CurrentValue.Returns(new MultiTenancyOptions<TenantInfo>
        {
            Tenants = new List<TenantInfo>
            {
                new(AlphaTenantId, "Alpha")
            }
        });

        var store = new ConfigurationTenantStore<TenantInfo>(optionsMonitor);
        var result = await store.GetTenantAsync(MissingTenantId);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be(TenantErrors.NotFound(MissingTenantId).Code);
        result.Error.Description.Should().Be(TenantErrors.NotFound(MissingTenantId).Description);
    }

    [Fact]
    public async Task GetTenantAsync_NullTenantsList_ReturnsFailure()
    {
        var optionsMonitor = Substitute.For<IOptionsMonitor<MultiTenancyOptions<TenantInfo>>>();
        optionsMonitor.CurrentValue.Returns(new MultiTenancyOptions<TenantInfo>
        {
            Tenants = null!
        });

        var store = new ConfigurationTenantStore<TenantInfo>(optionsMonitor);
        var result = await store.GetTenantAsync(AlphaTenantId);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be(TenantErrors.NotFound(AlphaTenantId).Code);
    }

    [Fact]
    public async Task ExplicitITenantStore_GetTenantAsync_SuccessAndFailure()
    {
        var optionsMonitor = Substitute.For<IOptionsMonitor<MultiTenancyOptions<TenantInfo>>>();
        optionsMonitor.CurrentValue.Returns(new MultiTenancyOptions<TenantInfo>
        {
            Tenants = new List<TenantInfo>
            {
                new(AlphaTenantId, "Alpha")
            }
        });

        ITenantStore store = new ConfigurationTenantStore<TenantInfo>(optionsMonitor);

        // Success
        var successResult = await store.GetTenantAsync(AlphaTenantId, CancellationToken.None);
        successResult.IsSuccess.Should().BeTrue();
        successResult.Value.Id.Should().Be(AlphaTenantId);
        successResult.Value.Name.Should().Be("Alpha");

        // Failure
        var failureResult = await store.GetTenantAsync(MissingTenantId, CancellationToken.None);
        failureResult.IsSuccess.Should().BeFalse();
        failureResult.Error.Code.Should().Be(TenantErrors.NotFound(MissingTenantId).Code);
        failureResult.Error.Description.Should().Be(TenantErrors.NotFound(MissingTenantId).Description);
    }

    [Fact]
    public async Task GetTenantByIdentifierAsync_ExistingTenantName_CaseInsensitive_ReturnsSuccess()
    {
        var optionsMonitor = Substitute.For<IOptionsMonitor<MultiTenancyOptions<TenantInfo>>>();
        optionsMonitor.CurrentValue.Returns(new MultiTenancyOptions<TenantInfo>
        {
            Tenants = new List<TenantInfo>
            {
                new(AlphaTenantId, "Alpha")
            }
        });

        var store = new ConfigurationTenantStore<TenantInfo>(optionsMonitor);
        var result = await store.GetTenantByIdentifierAsync("ALPHA");

        result.IsSuccess.Should().BeTrue();
        result.Value.Id.Should().Be(AlphaTenantId);
        result.Value.Name.Should().Be("Alpha");
    }

    [Fact]
    public async Task GetTenantByIdentifierAsync_ValidGuidString_MatchesTenantId_ReturnsSuccess()
    {
        var optionsMonitor = Substitute.For<IOptionsMonitor<MultiTenancyOptions<TenantInfo>>>();
        optionsMonitor.CurrentValue.Returns(new MultiTenancyOptions<TenantInfo>
        {
            Tenants = new List<TenantInfo>
            {
                new(BetaTenantId, "Beta")
            }
        });

        var store = new ConfigurationTenantStore<TenantInfo>(optionsMonitor);
        var result = await store.GetTenantByIdentifierAsync(BetaGuid.ToString());

        result.IsSuccess.Should().BeTrue();
        result.Value.Id.Should().Be(BetaTenantId);
        result.Value.Name.Should().Be("Beta");
    }

    [Fact]
    public async Task GetTenantByIdentifierAsync_ValidGuidString_NonExistent_ReturnsFailure()
    {
        var optionsMonitor = Substitute.For<IOptionsMonitor<MultiTenancyOptions<TenantInfo>>>();
        optionsMonitor.CurrentValue.Returns(new MultiTenancyOptions<TenantInfo>
        {
            Tenants = new List<TenantInfo>
            {
                new(BetaTenantId, "Beta")
            }
        });

        var store = new ConfigurationTenantStore<TenantInfo>(optionsMonitor);
        var result = await store.GetTenantByIdentifierAsync(MissingGuid.ToString());

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be(TenantErrors.NotFound(MissingTenantId).Code);
        result.Error.Description.Should().Be(TenantErrors.NotFound(MissingTenantId).Description);
    }

    [Fact]
    public async Task GetTenantByIdentifierAsync_NonGuid_NonExistentName_ReturnsNotFoundFailure()
    {
        var optionsMonitor = Substitute.For<IOptionsMonitor<MultiTenancyOptions<TenantInfo>>>();
        optionsMonitor.CurrentValue.Returns(new MultiTenancyOptions<TenantInfo>
        {
            Tenants = new List<TenantInfo>
            {
                new(AlphaTenantId, "Alpha")
            }
        });

        var store = new ConfigurationTenantStore<TenantInfo>(optionsMonitor);
        var result = await store.GetTenantByIdentifierAsync("non-existent-tenant");

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Tenant.NotFound");
        result.Error.Description.Should().Be("Tenant with identifier 'non-existent-tenant' was not found in configuration.");
    }

    [Fact]
    public async Task GetTenantByIdentifierAsync_NullTenantsList_NonGuid_ReturnsNotFoundFailure()
    {
        var optionsMonitor = Substitute.For<IOptionsMonitor<MultiTenancyOptions<TenantInfo>>>();
        optionsMonitor.CurrentValue.Returns(new MultiTenancyOptions<TenantInfo>
        {
            Tenants = null!
        });

        var store = new ConfigurationTenantStore<TenantInfo>(optionsMonitor);
        var result = await store.GetTenantByIdentifierAsync("non-existent-tenant");

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Tenant.NotFound");
        result.Error.Description.Should().Be("Tenant with identifier 'non-existent-tenant' was not found in configuration.");
    }

    [Fact]
    public async Task ExplicitITenantLookupStore_GetTenantByIdentifierAsync_SuccessAndFailure()
    {
        var optionsMonitor = Substitute.For<IOptionsMonitor<MultiTenancyOptions<TenantInfo>>>();
        optionsMonitor.CurrentValue.Returns(new MultiTenancyOptions<TenantInfo>
        {
            Tenants = new List<TenantInfo>
            {
                new(AlphaTenantId, "Alpha")
            }
        });

        ITenantLookupStore store = new ConfigurationTenantStore<TenantInfo>(optionsMonitor);

        // Success by Name
        var successResult = await store.GetTenantByIdentifierAsync("Alpha", CancellationToken.None);
        successResult.IsSuccess.Should().BeTrue();
        successResult.Value.Id.Should().Be(AlphaTenantId);
        successResult.Value.Name.Should().Be("Alpha");

        // Failure
        var failureResult = await store.GetTenantByIdentifierAsync("Unknown", CancellationToken.None);
        failureResult.IsSuccess.Should().BeFalse();
        failureResult.Error.Code.Should().Be("Tenant.NotFound");
        failureResult.Error.Description.Should().Be("Tenant with identifier 'Unknown' was not found in configuration.");
    }

    [Fact]
    public async Task AddConfigurationTenantStore_RepeatedRegistrationAndNullOptionsSnapshot_ResolvesAllInterfacesIdempotently()
    {
        var services = new ServiceCollection();
        services.AddConfigurationTenantStore<TenantInfo>(opts =>
        {
            opts.Tenants.Add(new TenantInfo(AlphaTenantId, "Alpha"));
        });
        // Second call exercises cached static factory delegates and TryAddSingleton idempotency
        services.AddConfigurationTenantStore<TenantInfo>(_ => { });

        using var sp = services.BuildServiceProvider();
        var typedStore = sp.GetRequiredService<ITenantStore<TenantInfo>>();
        var untypedStore = sp.GetRequiredService<ITenantStore>();
        var typedLookup = sp.GetRequiredService<ITenantLookupStore<TenantInfo>>();
        var untypedLookup = sp.GetRequiredService<ITenantLookupStore>();

        typedStore.Should().BeSameAs(untypedStore);
        typedLookup.Should().BeSameAs(untypedLookup);
        (await untypedLookup.GetTenantByIdentifierAsync("Alpha")).IsSuccess.Should().BeTrue();

        // Null options CurrentValue branch
        var nullMonitor = Substitute.For<IOptionsMonitor<MultiTenancyOptions<TenantInfo>>>();
        nullMonitor.CurrentValue.Returns((MultiTenancyOptions<TenantInfo>)null!);
        using var emptyStore = new ConfigurationTenantStore<TenantInfo>(nullMonitor);
        (await emptyStore.GetTenantAsync(AlphaTenantId)).IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task MT_ADV_044_ConcurrentHotReloadAndCorruptConfig_ZeroTransientMisses()
    {
        var monitor = new LiveReloadableOptionsMonitor(new MultiTenancyOptions<TenantInfo>
        {
            Tenants =
            [
                new TenantInfo(AlphaTenantId, "Alpha"),
                new TenantInfo(BetaTenantId, "Beta")
            ]
        });

        using var store = new ConfigurationTenantStore<TenantInfo>(monitor);
        using var startGate = new ManualResetEventSlim(false);
        var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();

        var readers = Enumerable.Range(0, 32).Select(workerId => Task.Run(async () =>
        {
            startGate.Wait();
            try
            {
                for (var i = 0; i < 200; i++)
                {
                    var byId = await store.GetTenantAsync(AlphaTenantId).ConfigureAwait(false);
                    if (!byId.IsSuccess || byId.Value.Id != AlphaTenantId)
                    {
                        throw new InvalidOperationException($"Reader {workerId} observed transient miss by ID at iteration {i}.");
                    }

                    var bySlug = await store.GetTenantByIdentifierAsync("alpha").ConfigureAwait(false);
                    if (!bySlug.IsSuccess || bySlug.Value.Id != AlphaTenantId)
                    {
                        throw new InvalidOperationException($"Reader {workerId} observed transient miss by slug at iteration {i}.");
                    }
                }
            }
            catch (Exception ex)
            {
                errors.Enqueue(ex);
            }
        })).ToArray();

        var reloader = Task.Run(() =>
        {
            startGate.Wait();
            for (var r = 0; r < 60; r++)
            {
                if (r % 2 == 0)
                {
                    // Valid hot-reload swap
                    monitor.Reload(new MultiTenancyOptions<TenantInfo>
                    {
                        Tenants =
                        [
                            new TenantInfo(AlphaTenantId, "Alpha"),
                            new TenantInfo(BetaTenantId, $"Beta-{r}")
                        ]
                    });
                }
                else
                {
                    // Corrupt hot-reload (null entry or duplicate TenantId) must fail closed while preserving last good snapshot
                    var corrupt = new MultiTenancyOptions<TenantInfo>
                    {
                        Tenants = r % 4 == 1
                            ? [null!, new TenantInfo(AlphaTenantId, "Alpha")]
                            : [new TenantInfo(AlphaTenantId, "Alpha"), new TenantInfo(AlphaTenantId, "Alpha-Dup")]
                    };
                    Assert.Throws<InvalidOperationException>(() => monitor.Reload(corrupt));
                }
            }
        });

        startGate.Set();
        await Task.WhenAll(readers.Append(reloader));
        errors.Should().BeEmpty();
    }

    private sealed class LiveReloadableOptionsMonitor(MultiTenancyOptions<TenantInfo> initial)
        : IOptionsMonitor<MultiTenancyOptions<TenantInfo>>
    {
        private MultiTenancyOptions<TenantInfo> _current = initial;
        private event Action<MultiTenancyOptions<TenantInfo>, string?>? Changed;

        public MultiTenancyOptions<TenantInfo> CurrentValue => Volatile.Read(ref _current);

        public MultiTenancyOptions<TenantInfo> Get(string? name) => CurrentValue;

        public IDisposable OnChange(Action<MultiTenancyOptions<TenantInfo>, string?> listener)
        {
            Changed += listener;
            return new ChangeSubscription(() => Changed -= listener);
        }

        public void Reload(MultiTenancyOptions<TenantInfo> next)
        {
            Volatile.Write(ref _current, next);
            Changed?.Invoke(next, Microsoft.Extensions.Options.Options.DefaultName);
        }

        private sealed class ChangeSubscription(Action onDispose) : IDisposable
        {
            public void Dispose() => onDispose();
        }
    }
}
