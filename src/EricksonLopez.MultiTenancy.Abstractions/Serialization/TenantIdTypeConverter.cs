// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace EricksonLopez.MultiTenancy.Serialization;

/// <summary>
/// Converts <see cref="TenantId"/> values to and from <see cref="string"/> and <see cref="Guid"/> representations
/// for configuration binding and component model conversion.
/// </summary>
public sealed class TenantIdTypeConverter : TypeConverter
{
    /// <inheritdoc />
    public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType) =>
        sourceType == typeof(string) || sourceType == typeof(Guid) || base.CanConvertFrom(context, sourceType);

    /// <inheritdoc />
    public override bool CanConvertTo(ITypeDescriptorContext? context, [NotNullWhen(true)] Type? destinationType) =>
        destinationType == typeof(string) || destinationType == typeof(Guid) || base.CanConvertTo(context, destinationType);

    /// <inheritdoc />
    public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value)
    {
        if (value is string str)
        {
            return TenantId.Parse(str, culture);
        }

        if (value is Guid guid)
        {
            return TenantId.Create(guid);
        }

        return base.ConvertFrom(context, culture, value);
    }

    /// <inheritdoc />
    public override object? ConvertTo(ITypeDescriptorContext? context, CultureInfo? culture, object? value, Type destinationType)
    {
        ArgumentNullException.ThrowIfNull(destinationType);

        if (value is TenantId tenantId)
        {
            if (destinationType == typeof(string))
            {
                return tenantId.ToString("D", culture);
            }

            if (destinationType == typeof(Guid))
            {
                return tenantId.Value;
            }
        }

        return base.ConvertTo(context, culture, value, destinationType);
    }
}
