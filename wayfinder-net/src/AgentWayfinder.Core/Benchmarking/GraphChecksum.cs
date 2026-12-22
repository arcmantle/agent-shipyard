using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Benchmarking;

public static class GraphChecksum
{
	public static async ValueTask<string> ComputeAsync(
		IGraphStore store,
		Snapshot snapshot,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(store);

		using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
		using var sink = new ChecksumExportSink(hash);
		await store.ExportAsync(snapshot, new ExportRequest(), sink, cancellationToken).ConfigureAwait(false);

		Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
		hash.GetHashAndReset(digest);
		return "sha256:" + Convert.ToHexStringLower(digest);
	}

	private sealed class ChecksumExportSink : IExportSink, IDisposable
	{
		private static ReadOnlySpan<byte> NodePrefix => "node\0"u8;
		private static ReadOnlySpan<byte> EdgePrefix => "edge\0"u8;

		private readonly IncrementalHash _hash;
		private byte[] _buffer;

		public ChecksumExportSink(IncrementalHash hash)
		{
			_hash = hash;
			_buffer = ArrayPool<byte>.Shared.Rent(4096);
		}

		public void WriteNode(Node node) =>
			AppendRecord(NodePrefix, node.Id, node.Kind, node.QualifiedName);

		public void WriteEdge(Edge edge) =>
			AppendRecord(EdgePrefix, edge.SourceId, edge.TargetId, edge.Relation);

		private void AppendRecord(ReadOnlySpan<byte> prefix, string field1, string field2, string field3)
		{
			var maxBytes = prefix.Length +
				Encoding.UTF8.GetMaxByteCount(field1.Length) +
				Encoding.UTF8.GetMaxByteCount(field2.Length) +
				Encoding.UTF8.GetMaxByteCount(field3.Length) + 3;

			if (_buffer.Length < maxBytes)
			{
				var replacement = ArrayPool<byte>.Shared.Rent(maxBytes);
				ArrayPool<byte>.Shared.Return(_buffer);
				_buffer = replacement;
			}

			var span = _buffer.AsSpan();
			prefix.CopyTo(span);
			var offset = prefix.Length;

			offset += Encoding.UTF8.GetBytes(field1, span[offset..]);
			span[offset++] = 0;
			offset += Encoding.UTF8.GetBytes(field2, span[offset..]);
			span[offset++] = 0;
			offset += Encoding.UTF8.GetBytes(field3, span[offset..]);
			span[offset++] = (byte)'\n';

			_hash.AppendData(span[..offset]);
		}

		public void Dispose()
		{
			if (_buffer.Length > 0)
			{
				ArrayPool<byte>.Shared.Return(_buffer);
				_buffer = [];
			}
		}
	}
}
