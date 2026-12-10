namespace AgentLogbook.Testing;

/// <summary>
/// Fake <c>security</c> and <c>secret-tool</c> programs for tests. A test gives <see cref="BinFolder"/> as AGENT_LOGBOOK_CREDENTIAL_TOOL_FOLDER of the environment that it gives to the tool,
/// so the tool never reaches the real operating-system credential store. The secrets are plain files in <see cref="StoreFolder"/>.
/// </summary>
internal sealed class FakeCredentialTools : IDisposable
{
	private readonly string root;

	public FakeCredentialTools()
	{
		root = Directory.CreateTempSubdirectory("fake-credentials-").FullName;
		StoreFolder = Path.Combine(root, "store");
		BinFolder = Path.Combine(root, "bin");
		Directory.CreateDirectory(StoreFolder);
		Directory.CreateDirectory(BinFolder);
		if (!OperatingSystem.IsWindows())
		{
			Write("security", Security(StoreFolder));
			Write("secret-tool", SecretTool(StoreFolder));
		}
	}

	/// <summary>The folder with the fake tools. It is the value of AGENT_LOGBOOK_CREDENTIAL_TOOL_FOLDER in a test environment, so a tool that is not here is not found.</summary>
	public string BinFolder { get; }

	public string StoreFolder { get; }

	/// <summary>The secrets that the tools hold, by file name.</summary>
	public IReadOnlyList<string> StoredSecrets => [.. Directory.GetFiles(StoreFolder).Select(File.ReadAllText)];

	public void Dispose() => Directory.Delete(root, recursive: true);

	/// <summary>True on the systems that have a shell for the fake tools.</summary>
	public static bool IsSupported => !OperatingSystem.IsWindows();

	[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
	private void Write(string name, string script)
	{
		var path = Path.Combine(BinFolder, name);
		File.WriteAllText(path, script);
		File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
	}

	private static string Security(string store) => $$"""
		#!/bin/sh
		PATH="$PATH:/usr/bin:/bin"
		op="$1"; shift
		a=''; s=''; w=''
		while [ $# -gt 0 ]; do
		  case "$1" in
		    -a) a="$2"; shift ;;
		    -s) s="$2"; shift ;;
		    -w) if [ "$op" = add-generic-password ]; then w="$2"; shift; fi ;;
		  esac
		  shift
		done
		file="{{store}}/$(printf '%s' "$s:$a" | tr -c 'A-Za-z0-9' '_')"
		case "$op" in
		  add-generic-password) printf '%s' "$w" > "$file" ;;
		  find-generic-password) [ -f "$file" ] || exit 44; cat "$file"; echo ;;
		  delete-generic-password) [ -f "$file" ] || exit 44; rm "$file" ;;
		  *) exit 2 ;;
		esac
		""";

	private static string SecretTool(string store) => $$"""
		#!/bin/sh
		PATH="$PATH:/usr/bin:/bin"
		op="$1"; shift
		service=''; account=''
		while [ $# -gt 0 ]; do
		  case "$1" in
		    service) service="$2"; shift ;;
		    account) account="$2"; shift ;;
		  esac
		  shift
		done
		file="{{store}}/$(printf '%s' "$service:$account" | tr -c 'A-Za-z0-9' '_')"
		case "$op" in
		  store) cat > "$file" ;;
		  lookup) [ -f "$file" ] || exit 1; cat "$file" ;;
		  clear) rm -f "$file" ;;
		  *) exit 2 ;;
		esac
		""";
}
