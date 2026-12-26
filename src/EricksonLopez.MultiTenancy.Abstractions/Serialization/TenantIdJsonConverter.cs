// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Buffers.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EricksonLopez.MultiTenancy.Serialization;

/// <summary>
/// Converts a <see cref="TenantId"/> value to or from JSON representation using zero-allocation UTF-8 parsing and formatting.
/// </summary>
public sealed class TenantIdJsonConverter : JsonConverter<TenantId>
{
    private const int _maxStackCharBufferLength = 68;

    /// <inheritdoc />
    public override TenantId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return TenantId.Empty;
        }

        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException($"Unexpected JSON token '{reader.TokenType}' when parsing TenantId.");
        }

        var byteLength = reader.HasValueSequence
            ? reader.ValueSequence.Length
            : reader.ValueSpan.Length;

        if (byteLength <= _maxStackCharBufferLength)
        {
            Span<char> charBuffer = stackalloc char[_maxStackCharBufferLength];
            var charsWritten = reader.CopyString(charBuffer);
            var span = charBuffer[..charsWritten];
            if (span.IsWhiteSpace())
            {
                return TenantId.Empty;
            }

            if (Guid.TryParse(span, out var guid))
            {
                return new TenantId(guid);
            }
        }
        else
        {
            var stringValue = reader.GetString()!;
            if (string.IsNullOrWhiteSpace(stringValue))
            {
                return TenantId.Empty;
            }

            if (Guid.TryParse(stringValue, out var guid))
            {
                return new TenantId(guid);
            }
        }

        throw new JsonException($"Unable to parse '{TenantErrors.SanitizeUntrustedValue(reader.GetString())}' as a valid TenantId.");
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, TenantId value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.Value);
    }

    /// <inheritdoc />
    public override TenantId ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.PropertyName)
        {
            throw new JsonException($"Unexpected JSON token '{reader.TokenType}' when parsing TenantId property name.");
        }

        var byteLength = reader.HasValueSequence
            ? reader.ValueSequence.Length
            : reader.ValueSpan.Length;

        if (byteLength <= _maxStackCharBufferLength)
        {
            Span<char> charBuffer = stackalloc char[_maxStackCharBufferLength];
            var charsWritten = reader.CopyString(charBuffer);
            var span = charBuffer[..charsWritten];
            if (!span.IsWhiteSpace() && Guid.TryParse(span, out var parsed))
            {
                if (parsed == Guid.Empty)
                {
                    throw new JsonException("Unable to parse empty GUID as a valid TenantId property name.");
                }

                return new TenantId(parsed);
            }
        }

        throw new JsonException($"Unable to parse '{TenantErrors.SanitizeUntrustedValue(reader.GetString())}' as a valid TenantId property name.");
    }

    /// <inheritdoc />
    public override void WriteAsPropertyName(Utf8JsonWriter writer, TenantId value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        Span<byte> utf8Guid = stackalloc byte[36];
        _ = Utf8Formatter.TryFormat(value.Value, utf8Guid, out _);
        writer.WritePropertyName(utf8Guid);
    }
}
