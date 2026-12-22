using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace AgentWayfinder.Core.Graph;

public static class NodeId
{
	public static string Create(string kind, Span span)
	{
		ArgumentException.ThrowIfNullOrEmpty(kind);
		var path = span.Path ?? string.Empty;

		var kindByteCount = Encoding.UTF8.GetByteCount(kind);
		var pathByteCount = Encoding.UTF8.GetByteCount(path);
		var totalBytes = 4 + kindByteCount + 4 + pathByteCount + (4 * 8);

		byte[]? rented = null;
		System.Span<byte> buffer = totalBytes <= 512
			? stackalloc byte[totalBytes]
			: (rented = ArrayPool<byte>.Shared.Rent(totalBytes)).AsSpan(0, totalBytes);

		try
		{
			var offset = 0;
			BinaryPrimitives.WriteUInt32BigEndian(buffer.Slice(offset, 4), (uint)kindByteCount);
			offset += 4;
			Encoding.UTF8.GetBytes(kind, buffer.Slice(offset, kindByteCount));
			offset += kindByteCount;

			BinaryPrimitives.WriteUInt32BigEndian(buffer.Slice(offset, 4), (uint)pathByteCount);
			offset += 4;
			Encoding.UTF8.GetBytes(path, buffer.Slice(offset, pathByteCount));
			offset += pathByteCount;

			BinaryPrimitives.WriteUInt64BigEndian(buffer.Slice(offset, 8), unchecked((ulong)(long)span.StartLine));
			offset += 8;
			BinaryPrimitives.WriteUInt64BigEndian(buffer.Slice(offset, 8), unchecked((ulong)(long)span.StartColumn));
			offset += 8;
			BinaryPrimitives.WriteUInt64BigEndian(buffer.Slice(offset, 8), unchecked((ulong)(long)span.EndLine));
			offset += 8;
			BinaryPrimitives.WriteUInt64BigEndian(buffer.Slice(offset, 8), unchecked((ulong)(long)span.EndColumn));

			System.Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
			SHA256.HashData(buffer, hash);
			return string.Create(kind.Length + 1 + (SHA256.HashSizeInBytes * 2), (kind, hashBytes: Convert.ToHexStringLower(hash)), static (chars, state) =>
			{
				state.kind.CopyTo(chars);
				chars[state.kind.Length] = ':';
				state.hashBytes.CopyTo(chars[(state.kind.Length + 1)..]);
			});
		}
		finally
		{
			if (rented is not null)
			{
				ArrayPool<byte>.Shared.Return(rented);
			}
		}
	}
}
