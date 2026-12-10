namespace AgentLogbook.Client.SavedLogins;

/// <summary>
/// The PowerShell script that writes, reads or deletes one generic credential of the Windows credential store. The script holds no secret: <c>set</c> reads
/// the secret from standard input as Base64 of UTF-8 text, and <c>get</c> writes it to standard output in the same form.
/// </summary>
internal static class WindowsCredentialScript
{
	/// <summary>The script for <paramref name="action"/> (<c>set</c>, <c>get</c> or <c>delete</c>). A missing credential exits with 44.</summary>
	public static string Build(string action, string target)
	{
		var preamble = $$"""

			$ErrorActionPreference = "Stop"
			Add-Type -Namespace AgentLogbook -Name Cred -MemberDefinition @'
			[StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
			public struct CREDENTIAL {
				public int Flags;
				public int Type;
				public string TargetName;
				public string Comment;
				public long LastWritten;
				public int CredentialBlobSize;
				public IntPtr CredentialBlob;
				public int Persist;
				public int AttributeCount;
				public IntPtr Attributes;
				public string TargetAlias;
				public string UserName;
			}
			[DllImport("advapi32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
			public static extern bool CredWrite(ref CREDENTIAL credential, int flags);
			[DllImport("advapi32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
			public static extern bool CredRead(string target, int type, int reservedFlag, out IntPtr credentialPtr);
			[DllImport("advapi32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
			public static extern bool CredDelete(string target, int type, int flags);
			[DllImport("advapi32.dll")]
			public static extern void CredFree(IntPtr cred);
			'@
			$target = '{{target.Replace("'", "''")}}'

			""";

		return action switch
		{
			"set" => $$"""
				{{preamble}}
				$encoded = [Console]::In.ReadToEnd().Trim()
				$secret = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($encoded))
				$bytes = [System.Text.Encoding]::Unicode.GetBytes($secret)
				$blob = [Runtime.InteropServices.Marshal]::AllocHGlobal($bytes.Length)
				[Runtime.InteropServices.Marshal]::Copy($bytes, 0, $blob, $bytes.Length)
				$cred = New-Object AgentLogbook.Cred+CREDENTIAL
				$cred.Type = 1
				$cred.TargetName = $target
				$cred.CredentialBlobSize = $bytes.Length
				$cred.CredentialBlob = $blob
				$cred.Persist = 2
				$ok = [AgentLogbook.Cred]::CredWrite([ref]$cred, 0)
				[Runtime.InteropServices.Marshal]::FreeHGlobal($blob)
				if (-not $ok) { exit 1 }

				""",
			"get" => $$"""
				{{preamble}}
				$ptr = [IntPtr]::Zero
				$ok = [AgentLogbook.Cred]::CredRead($target, 1, 0, [ref]$ptr)
				if (-not $ok) { exit 44 }
				$cred = [Runtime.InteropServices.Marshal]::PtrToStructure($ptr, [type][AgentLogbook.Cred+CREDENTIAL])
				$bytes = New-Object byte[] $cred.CredentialBlobSize
				[Runtime.InteropServices.Marshal]::Copy($cred.CredentialBlob, $bytes, 0, $cred.CredentialBlobSize)
				[AgentLogbook.Cred]::CredFree($ptr)
				$text = [System.Text.Encoding]::Unicode.GetString($bytes)
				[Console]::Out.Write([Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($text)))

				""",
			_ => $$"""
				{{preamble}}
				$ok = [AgentLogbook.Cred]::CredDelete($target, 1, 0)
				if (-not $ok) { exit 44 }

				""",
		};
	}
}
