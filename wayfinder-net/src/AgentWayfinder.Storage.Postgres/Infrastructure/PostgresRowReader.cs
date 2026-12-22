using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;
using Npgsql;

namespace AgentWayfinder.Storage.Postgres.Infrastructure;

internal static class PostgresRowReader
{
	internal static Node ReadNode(NpgsqlDataReader reader, int offset = 0) =>
		new(
			reader.GetString(offset),
			reader.GetString(offset + 1),
			reader.GetString(offset + 2),
			reader.GetString(offset + 3),
			ReadFactEvidence(reader, offset + 4));

	internal static Edge ReadEdge(NpgsqlDataReader reader, int offset = 0) =>
		new(
			reader.GetString(offset),
			reader.GetString(offset + 1),
			reader.GetString(offset + 2),
			ReadFactEvidence(reader, offset + 3));

	internal static FactEvidence ReadFactEvidence(NpgsqlDataReader reader, int offset = 0) =>
		new(
			new Span(
				reader.GetString(offset),
				reader.GetInt32(offset + 1),
				reader.GetInt32(offset + 2),
				reader.GetInt32(offset + 3),
				reader.GetInt32(offset + 4)),
			reader.GetString(offset + 5),
			reader.GetString(offset + 6),
			reader.GetString(offset + 7),
			reader.GetString(offset + 8));

	internal static SymbolReference ReadSymbolReference(NpgsqlDataReader reader, int offset = 0) =>
		new(
			reader.GetString(offset),
			reader.GetString(offset + 1),
			reader.GetString(offset + 2),
			reader.GetString(offset + 3),
			ReadFactEvidence(reader, offset + 4));

	internal static ExportedSurface ReadExportedSurface(NpgsqlDataReader reader, int offset = 0) =>
		new(
			reader.GetString(offset),
			reader.GetString(offset + 1));

	internal static Diagnostic ReadDiagnostic(NpgsqlDataReader reader, int offset = 0) =>
		new(
			reader.GetString(offset),
			reader.GetString(offset + 1));

	internal static ModuleBinding ReadModuleBinding(NpgsqlDataReader reader, int offset = 0) =>
		new(
			reader.GetString(offset),
			reader.GetString(offset + 1),
			reader.GetString(offset + 2));

	internal static CatalogUnit ReadCatalogUnit(NpgsqlDataReader reader, int offset = 0) =>
		new(
			NodeId: reader.GetString(offset),
			Name: reader.GetString(offset + 1),
			Kind: reader.GetString(offset + 2),
			Owner: reader.GetString(offset + 3),
			Signature: reader.GetString(offset + 4),
			DeclarationSource: reader.GetString(offset + 7),
			Comments: DeserializeStringList(reader.GetString(offset + 5)),
			IdentifierTokens: DeserializeStringList(reader.GetString(offset + 6)));

	internal static DateTimeOffset ReadUtcDateTimeOffset(NpgsqlDataReader reader, int ordinal) =>
		reader.GetFieldValue<DateTimeOffset>(ordinal).ToUniversalTime();

	internal static DateTimeOffset? ReadNullableUtcDateTimeOffset(NpgsqlDataReader reader, int ordinal) =>
		reader.IsDBNull(ordinal)
			? null
			: reader.GetFieldValue<DateTimeOffset>(ordinal).ToUniversalTime();

	internal static long? ReadNullableInt64(NpgsqlDataReader reader, int ordinal) =>
		reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal);

	internal static double? ReadNullableDouble(NpgsqlDataReader reader, int ordinal) =>
		reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal);

	internal static string SerializeStringList(IReadOnlyList<string>? values) =>
		JsonSerializer.Serialize(values ?? [], PostgresJsonContext.Default.IReadOnlyListString);

	internal static string[] DeserializeStringList(string? json)
	{
		if (string.IsNullOrWhiteSpace(json))
		{
			return [];
		}

		return JsonSerializer.Deserialize(json, PostgresJsonContext.Default.StringArray) ?? [];
	}

	internal static byte[] EncodeVectorBytes(IReadOnlyList<float> vector)
	{
		ArgumentNullException.ThrowIfNull(vector);
		ValidateVectorDimensions(vector.Count);

		var bytes = new byte[vector.Count * sizeof(float)];
		for (var i = 0; i < vector.Count; i++)
		{
			var value = vector[i];
			if (!float.IsFinite(value))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					"catalog embedding vector contains a non-finite component");
			}

			BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * sizeof(float), sizeof(float)), value);
		}

		return bytes;
	}

	internal static float[] DecodeVectorBytes(ReadOnlySpan<byte> bytes)
	{
		if (bytes.IsEmpty || bytes.Length % sizeof(float) != 0)
		{
			throw new StorageException(
				StorageErrorCode.Unknown,
				"read catalog embedding: invalid vector encoding");
		}

		var count = bytes.Length / sizeof(float);
		var vector = new float[count];
		for (var i = 0; i < count; i++)
		{
			vector[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(i * sizeof(float), sizeof(float)));
		}

		return vector;
	}

	internal static string FormatPgVectorLiteral(IReadOnlyList<float> vector)
	{
		ArgumentNullException.ThrowIfNull(vector);
		ValidateVectorDimensions(vector.Count);

		var builder = new StringBuilder((vector.Count * 12) + 2);
		builder.Append('[');
		for (var i = 0; i < vector.Count; i++)
		{
			if (i > 0)
			{
				builder.Append(',');
			}

			var value = vector[i];
			if (!float.IsFinite(value))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					"catalog embedding vector contains a non-finite component");
			}

			builder.Append(value.ToString("G9", CultureInfo.InvariantCulture));
		}

		builder.Append(']');
		return builder.ToString();
	}

	internal static string FormatPgVectorLiteral(ReadOnlySpan<float> vector)
	{
		ValidateVectorDimensions(vector.Length);

		var builder = new StringBuilder((vector.Length * 12) + 2);
		builder.Append('[');
		for (var i = 0; i < vector.Length; i++)
		{
			if (i > 0)
			{
				builder.Append(',');
			}

			var value = vector[i];
			if (!float.IsFinite(value))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					"catalog embedding vector contains a non-finite component");
			}

			builder.Append(value.ToString("G9", CultureInfo.InvariantCulture));
		}

		builder.Append(']');
		return builder.ToString();
	}

	private static void ValidateVectorDimensions(int dimensions)
	{
		if (dimensions <= 0 || dimensions > PostgresSchema.MaxVectorDimensions)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				$"vector dimensions must be between 1 and {PostgresSchema.MaxVectorDimensions}");
		}
	}
}
