using AgentLogbook.Cli.Hook;

namespace AgentLogbook.Cli.Tests;

public class ShellCommandsTests
{
	[Test]
	[Arguments("""alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}' --json""")]
	[Arguments("""alog --project shipyard tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""/usr/local/bin/alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""C:\tools\alog.cmd tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""
.\alog.cmd tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'
""")]
	[Arguments("""bin\alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""cd repo && alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""false || alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""echo hi; alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""
echo hi
alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'
""")]
	[Arguments("""A=1 B='x y' alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""env X=1 alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""env -i X=1 alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""timeout 5 alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""sudo alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}' | head -5""")]
	[Arguments("""x=$(alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}')""")]
	[Arguments("""echo "$(alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}')" """)]
	[Arguments("""(alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}')""")]
	[Arguments("""if true; then alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'; fi""")]
	[Arguments("""echo `alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'`""")]
	[Arguments("""echo `alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'`; echo done""")]
	[Arguments("""
alog tool instruction_retrieve \
  '{"request":{"requests":[{"key":"skill/tdd"}]}}'
""")]
	[Arguments("""
alog \
  tool instruction_retrieve \
  '{"request":{"requests":[{"key":"skill/tdd"}]}}' --json
""")]
	[Arguments("""
x=$((1<<2))
alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'
""")]
	[Arguments("""
(( x << 1 ))
alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'
""")]
	[Arguments("""alog tool instruction_retrieve 2>/dev/null '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""alog tool instruction_retrieve --json '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""alog tool instruction_retrieve "{\"request\":{\"requests\":[{\"key\":\"skill/tdd\"}]}}" """)]
	[Arguments("""
alog tool instruction_retrieve - <<'EOF'
{"request":{"requests":[{"key":"skill/tdd"}]}}
EOF
""")]
	[Arguments("""
alog tool instruction_retrieve - <<-EOF
	{"request":{"requests":[{"key":"skill/tdd"}]}}
	EOF
""")]
	[Arguments("""alog tool instruction_retrieve - <<< '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""echo '{"request":{"requests":[{"key":"skill/tdd"}]}}' | alog tool instruction_retrieve -""")]
	[Arguments("""echo '{"request":{"requests":[{"key":"skill/tdd"}]}}' | tee x | alog tool instruction_retrieve -""")]
	[Arguments("""printf '{"request":{"requests":[{"key":"skill/tdd"}]}}\n' | alog tool instruction_retrieve -""")]
	[Arguments("""printf '%s' '{"request":{"requests":[{"key":"skill/tdd"}]}}' | alog tool instruction_retrieve -""")]
	[Arguments("""
cat <<'EOF' | alog tool instruction_retrieve -
{"request":{"requests":[{"key":"skill/tdd"}]}}
EOF
""")]
	[Arguments("""alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}' 2>&1""")]
	[Arguments("""alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}' > out.json""")]
	[Arguments(""""bash -c "alog tool instruction_retrieve '{\"request\":{\"requests\":[{\"key\":\"skill/tdd\"}]}}'" """")]
	[Arguments(""""bash -lc "alog tool instruction_retrieve '{\"request\":{\"requests\":[{\"key\":\"skill/tdd\"}]}}'" """")]
	[Arguments(""""sh -c 'cd x && alog tool instruction_retrieve "{\"request\":{\"requests\":[{\"key\":\"skill/tdd\"}]}}"' """")]
	[Arguments(""""powershell -Command "alog tool instruction_retrieve '{\"request\":{\"requests\":[{\"key\":\"skill/tdd\"}]}}'" """")]
	[Arguments(""""pwsh -c "alog tool instruction_retrieve '{\"request\":{\"requests\":[{\"key\":\"skill/tdd\"}]}}'" """")]
	[Arguments(""""eval "alog tool instruction_retrieve '{\"request\":{\"requests\":[{\"key\":\"skill/tdd\"}]}}'" """")]
	[Arguments("""
bash <<EOF
alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'
EOF
""")]
	public async Task A_call_of_alog_that_retrieves_a_skill_is_found(string commandLine)
	{
		await Assert.That(ShellCommands.SkillRetrievals(commandLine)).IsEquivalentTo(["tdd"]);
	}

	[Test]
	[Arguments("""echo alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""echo 'alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}''""")]
	[Arguments("""grep -r 'alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'' .""")]
	[Arguments("""git commit -m "Explain alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'" """)]
	[Arguments("""
cat > t.cs <<'EOF'
alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'
EOF
""")]
	[Arguments("""
cat > t.cs <<EOF
x; alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'
EOF
""")]
	[Arguments("""
cat <<'EOF'
alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'
EOF
""")]
	[Arguments("""bun -e "console.log('alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'')" """)]
	[Arguments("""# alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""echo x # alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""alogx tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""alog tool resource_body '{"request":{"requests":[{"resource":"instructionSource","key":"skill/tdd"}]}}'""")]
	[Arguments("""alog tool instruction_retrieve '{"key":"agent/agent-logbook"}'""")]
	[Arguments("""alog tool instruction_retrieve '{"key":"skill/Bad_Name"}'""")]
	[Arguments("""alog tool instruction_retrieve '{"key":"skill/$NAME"}'""")]
	[Arguments("""alog tool instruction_retrieve '{"key":"$KEY"}'""")]
	[Arguments("""alog tool instruction_retrieve '{"key":"agent/x"}'""")]
	[Arguments("""alog tool resource_list '{"request":{"requests":[{"resource":"instructionSource","key":"skill/tdd"}]}}'""")]
	[Arguments("""echo '{"request":{"requests":[{"resource":"instructionSource","key":"skill/tdd"}]}}' | alog tool resource_list -""")]
	[Arguments("""echo '{"request":{"requests":[{"key":"skill/tdd"}]}}' | cat""")]
	[Arguments("""echo 'alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'' | tee log.txt""")]
	[Arguments("""printf '%s' "unterminated alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'""")]
	[Arguments("""bash -c 'echo alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}''""")]
	[Arguments(""""eval "echo alog tool instruction_retrieve '{\"request\":{\"requests\":[{\"key\":\"skill/tdd\"}]}}'" """")]
	[Arguments("""bash -c 'grep alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}' file'""")]
	[Arguments("""echo `echo alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'`""")]
	[Arguments("""
bash <<'EOF'
cat <<'X'
alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'
X
EOF
""")]
	[Arguments("")]
	public async Task Text_that_is_not_a_call_of_alog_is_not_found(string commandLine)
	{
		await Assert.That(ShellCommands.SkillRetrievals(commandLine)).IsEmpty();
	}

	[Test]
	public async Task Several_calls_give_several_skills_in_order_and_a_deep_nest_does_not_fail()
	{
		var commandLine = """alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/plan"}]}}' && alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/tdd"}]}}'""";
		var deep = string.Concat(Enumerable.Repeat("$(", 40)) + "alog tool instruction_retrieve '{\"request\":{\"requests\":[{\"key\":\"skill/x\"}]}}'" + new string(')', 40);

		await Assert.That(ShellCommands.SkillRetrievals(commandLine)).IsEquivalentTo(["plan", "tdd"]);
		await Assert.That(ShellCommands.SkillRetrievals(deep).Count).IsLessThanOrEqualTo(1);
	}
}
