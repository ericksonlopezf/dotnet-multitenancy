// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.Configuration;
using Microsoft.Extensions.Options;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public sealed class ConfigurationTenantStoreAdversarialTests
{
    private sealed class MutableOptionsMonitor<TOptions>(TOptions initial) : IOptionsMonitor<TOptions>
    {
        private TOptions _current = initial;
        private Action<TOptions, string?>? _listener;
        public int DisposedTokens { get; private set; }

        public TOptions CurrentValue => _current;

        public TOptions Get(string? name) => _current;

        public IDisposable? OnChange(Action<TOptions, string?> listener)
        {
            _listener += listener;
            return new Token(() =>
            {
                _listener -= listener;
                DisposedTokens++;
            });
        }

        public void TriggerChange(TOptions next)
        {
            _current = next;
            _listener?.Invoke(next, Options.DefaultName);
        }

        private sealed class Token(Action onDispose) : IDisposable
        {
            public void Dispose() => onDispose();
        }
    }

    [Fact]
    public async Task MT_ADV_044_HotReloadAtomicSwap_Stream_GuidPrecedence_ValidationAndTypeConverter()
    {
        // Verify TenantId TypeConverter enables ConfigurationBinder string -> TenantId conversion
        var idA = TenantId.NewId();
        var idB = TenantId.NewId();
        var converted = (TenantId)TypeDescriptor.GetConverter(typeof(TenantId)).ConvertFromInvariantString(idA.ToString("D"))!;
        converted.Should().Be(idA);

        var monitor = new MutableOptionsMonitor<MultiTenancyOptions<TenantInfo>>(new MultiTenancyOptions<TenantInfo>
        {
            Tenants =
            [
                new TenantInfo(idA, "alpha"),
                // Tenant B tries to hijack Tenant A's GUID by setting its Name to Tenant A's GUID string
                new TenantInfo(idB, idA.ToString("D"))
            ]
        });

        using var store = new ConfigurationTenantStore<TenantInfo>(monitor);

        // GUID-first lookup must return Tenant A, never hijacked by Tenant B's Name
        var guidLookup = await store.GetTenantByIdentifierAsync(idA.ToString("D"));
        guidLookup.IsSuccess.Should().BeTrue();
        guidLookup.Value.Id.Should().Be(idA);

        // Empty / whitespace / null / Empty-GUID lookups fail closed with exact InvalidId / NotFound codes
        var emptyGuidRes = await store.GetTenantAsync(TenantId.Empty);
        emptyGuidRes.IsFailure.Should().BeTrue();
        emptyGuidRes.Error.Code.Should().Be("Tenant.NotFound");

        var emptyStrRes = await store.GetTenantByIdentifierAsync("");
        emptyStrRes.IsFailure.Should().BeTrue();
        emptyStrRes.Error.Code.Should().Be("Tenant.InvalidId");

        var wsStrRes = await store.GetTenantByIdentifierAsync("   ");
        wsStrRes.IsFailure.Should().BeTrue();
        wsStrRes.Error.Code.Should().Be("Tenant.InvalidId");

        var nullStrRes = await store.GetTenantByIdentifierAsync(null!);
        nullStrRes.IsFailure.Should().BeTrue();
        nullStrRes.Error.Code.Should().Be("Tenant.InvalidId");

        // Stream typed and untyped
        var streamed = new List<TenantInfo>();
        await foreach (var item in store.GetAllStreamAsync())
        {
            streamed.Add(item);
        }

        streamed.Should().HaveCount(2);

        var untypedStreamed = new List<ITenantInfo>();
        await foreach (var item in ((ITenantStore)store).GetAllStreamAsync())
        {
            untypedStreamed.Add(item);
        }

        untypedStreamed.Should().HaveCount(2);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Func<Task> canceledGet = () => store.GetTenantAsync(idA, cts.Token);
        await canceledGet.Should().ThrowAsync<OperationCanceledException>();

        Func<Task> canceledIdent = () => store.GetTenantByIdentifierAsync("alpha", cts.Token);
        await canceledIdent.Should().ThrowAsync<OperationCanceledException>();

        Func<Task> canceledStream = async () =>
        {
            await foreach (var _ in store.GetAllStreamAsync(cts.Token))
            {
            }
        };
        await canceledStream.Should().ThrowAsync<OperationCanceledException>();

        Func<Task> canceledWithExtStream = async () =>
        {
            await foreach (var _ in store.GetAllStreamAsync().WithCancellation(cts.Token))
            {
            }
        };
        await canceledWithExtStream.Should().ThrowAsync<OperationCanceledException>();

        // Builder extension null guards
        Action actNullServices = () => ((Microsoft.Extensions.DependencyInjection.IServiceCollection)null!)
            .AddConfigurationTenantStore<TenantInfo>(_ => { });
        actNullServices.Should().Throw<ArgumentNullException>().WithParameterName("services");

        Action actNullConfigure = () => new Microsoft.Extensions.DependencyInjection.ServiceCollection()
            .AddConfigurationTenantStore<TenantInfo>(null!);
        actNullConfigure.Should().Throw<ArgumentNullException>().WithParameterName("configureOptions");

        // Hot-reload via OnChange atomically swaps the dual-index snapshot
        var idC = TenantId.NewId();
        monitor.TriggerChange(new MultiTenancyOptions<TenantInfo>
        {
            Tenants = [new TenantInfo(idC, "gamma")]
        });

        (await store.GetTenantAsync(idA)).IsFailure.Should().BeTrue();
        (await store.GetTenantByIdentifierAsync("gamma")).Value.Id.Should().Be(idC);

        // Dispose unsubscribes OnChange token idempotently
        store.Dispose();
        store.Dispose();
        monitor.DisposedTokens.Should().Be(1);

        // After Dispose, further monitor notifications do not mutate the disposed store
        monitor.TriggerChange(new MultiTenancyOptions<TenantInfo>
        {
            Tenants = [new TenantInfo(idA, "alpha")]
        });
        (await store.GetTenantAsync(idC)).IsSuccess.Should().BeTrue();

        // Reject invalid configuration entries (null entry, empty ID, empty Name, duplicate ID, duplicate Name) with exact error messages
        Action nullEntry = () => _ = new ConfigurationTenantStore<TenantInfo>(
            new MutableOptionsMonitor<MultiTenancyOptions<TenantInfo>>(new MultiTenancyOptions<TenantInfo> { Tenants = [null!] }));
        nullEntry.Should().Throw<InvalidOperationException>()
            .WithMessage("Configured tenant entry cannot be null.");

        Action emptyIdEntry = () => _ = new ConfigurationTenantStore<TenantInfo>(
            new MutableOptionsMonitor<MultiTenancyOptions<TenantInfo>>(new MultiTenancyOptions<TenantInfo> { Tenants = [new TenantInfo(TenantId.Empty, "bad")] }));
        emptyIdEntry.Should().Throw<InvalidOperationException>()
            .WithMessage("Configured tenant entry cannot have an empty TenantId.");

        Action emptyNameEntry = () => _ = new ConfigurationTenantStore<TenantInfo>(
            new MutableOptionsMonitor<MultiTenancyOptions<TenantInfo>>(new MultiTenancyOptions<TenantInfo> { Tenants = [new TenantInfo(idA, "   ")] }));
        emptyNameEntry.Should().Throw<InvalidOperationException>()
            .WithMessage($"Configured tenant '{idA}' cannot have a null or whitespace Name.");

        Action duplicateIdEntry = () => _ = new ConfigurationTenantStore<TenantInfo>(
            new MutableOptionsMonitor<MultiTenancyOptions<TenantInfo>>(new MultiTenancyOptions<TenantInfo>
            {
                Tenants = [new TenantInfo(idA, "one"), new TenantInfo(idA, "two")]
            }));
        duplicateIdEntry.Should().Throw<InvalidOperationException>()
            .WithMessage($"Duplicate TenantId '{idA}' detected in configuration.");

        Action duplicateNameEntry = () => _ = new ConfigurationTenantStore<TenantInfo>(
            new MutableOptionsMonitor<MultiTenancyOptions<TenantInfo>>(new MultiTenancyOptions<TenantInfo>
            {
                Tenants = [new TenantInfo(idA, "Same"), new TenantInfo(idB, "SAME")]
            }));
        duplicateNameEntry.Should().Throw<InvalidOperationException>()
            .WithMessage("Duplicate tenant Name 'Same' detected in configuration.");
    }
}
