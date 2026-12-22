using System.Runtime.InteropServices;

namespace AgentWayfinder.Core.Extraction.Native;

public readonly record struct TreeSitterLanguage(nint Handle)
{
	public static TreeSitterLanguage TypeScript() => new(TreeSitterNative.LanguageTypeScript());

	public static TreeSitterLanguage Tsx() => new(TreeSitterNative.LanguageTsx());

	public static TreeSitterLanguage JavaScript() => new(TreeSitterNative.LanguageJavaScript());

	public static TreeSitterLanguage Go() => new(TreeSitterNative.LanguageGo());

	public static TreeSitterLanguage CSharp() => new(TreeSitterNative.LanguageCSharp());

	internal uint SymbolCount => TreeSitterNative.LanguageSymbolCount(Handle);

	internal unsafe string GetSymbolName(ushort symbol)
	{
		var ptr = TreeSitterNative.LanguageSymbolName(Handle, symbol);
		return ptr is null ? string.Empty : Marshal.PtrToStringUTF8((nint)ptr) ?? string.Empty;
	}

	internal unsafe ushort GetFieldId(ReadOnlySpan<byte> utf8Name)
	{
		fixed (byte* ptr = utf8Name)
		{
			return TreeSitterNative.LanguageFieldIdForName(Handle, ptr, (uint)utf8Name.Length);
		}
	}
}

public sealed class TreeSitterParser : IDisposable
{
	private nint _handle;

	public TreeSitterParser()
	{
		_handle = TreeSitterNative.ParserNew();
		if (_handle == 0)
		{
			throw new InvalidOperationException("Failed to allocate native Tree-sitter parser.");
		}
	}

	~TreeSitterParser()
	{
		Release();
	}

	public void SetLanguage(TreeSitterLanguage language)
	{
		ObjectDisposedException.ThrowIf(_handle == 0, this);
		if (language.Handle == 0)
		{
			throw new ArgumentException("Tree-sitter language handle is null.", nameof(language));
		}
		var result = TreeSitterNative.ParserSetLanguage(_handle, language.Handle);
		GC.KeepAlive(this);
		if (result == 0)
		{
			throw new InvalidOperationException("Tree-sitter rejected the supplied language grammar.");
		}
	}

	public unsafe TreeSitterTree ParseUtf8(ReadOnlySpan<byte> utf8Source)
	{
		ObjectDisposedException.ThrowIf(_handle == 0, this);
		nint tree;
		fixed (byte* ptr = utf8Source)
		{
			tree = TreeSitterNative.ParserParseUtf8(_handle, ptr, (uint)utf8Source.Length);
		}
		GC.KeepAlive(this);

		if (tree == 0)
		{
			throw new InvalidOperationException("Tree-sitter failed to produce a syntax tree.");
		}
		return new TreeSitterTree(tree);
	}

	public void Dispose()
	{
		Release();
		GC.SuppressFinalize(this);
	}

	private void Release()
	{
		var handle = Interlocked.Exchange(ref _handle, 0);
		if (handle != 0)
		{
			TreeSitterNative.ParserDelete(handle);
		}
	}
}

public ref struct TreeSitterTree : IDisposable
{
	private nint _handle;

	internal TreeSitterTree(nint handle)
	{
		_handle = handle;
	}

	public readonly bool IsDisposed => _handle == 0;

	internal readonly TSNode RootNode
	{
		get
		{
			ObjectDisposedException.ThrowIf(_handle == 0, nameof(TreeSitterTree));
			TreeSitterNative.TreeRootNode(_handle, out var root);
			return root;
		}
	}

	public void Dispose()
	{
		var handle = _handle;
		if (handle != 0)
		{
			_handle = 0;
			TreeSitterNative.TreeDelete(handle);
		}
	}
}

internal ref struct TreeSitterCursor : IDisposable
{
	private TSTreeCursor _cursor;
	private bool _active;

	internal TreeSitterCursor(in TSNode root)
	{
		TreeSitterNative.TreeCursorNew(in root, out _cursor);
		_active = true;
	}

	internal readonly TSNode CurrentNode
	{
		get
		{
			TreeSitterNative.TreeCursorCurrentNode(in _cursor, out var node);
			return node;
		}
	}

	internal bool GotoFirstChild() => TreeSitterNative.TreeCursorGotoFirstChild(ref _cursor) != 0;

	internal bool GotoNextSibling() => TreeSitterNative.TreeCursorGotoNextSibling(ref _cursor) != 0;

	internal bool GotoParent() => TreeSitterNative.TreeCursorGotoParent(ref _cursor) != 0;

	public void Dispose()
	{
		if (_active)
		{
			_active = false;
			TreeSitterNative.TreeCursorDelete(ref _cursor);
		}
	}
}
