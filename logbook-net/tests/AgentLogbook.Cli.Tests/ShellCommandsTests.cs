using AgentLogbook.Cli.Hook;

namespace AgentLogbook.Cli.Tests;

public class ShellCommandsTests
{
	[Test]
	[Arguments("""alog instruction retrieve skill/tdd""")]
	[Arguments("""alog instruction retrieve skill/tdd --json""")]
	[Arguments("""alog --project shipyard instruction retrieve skill/tdd""")]
	[Arguments("""/usr/local/bin/alog instruction retrieve skill/tdd""")]
	[Arguments("""C:\tools\alog.cmd instruction retrieve skill/tdd""")]
	[Arguments("""
.\alog.cmd instruction retrieve skill/tdd
""")]
	[Arguments("""bin\alog instruction retrieve skill/tdd""")]
	[Arguments("""cd repo && alog instruction retrieve skill/tdd""")]
	[Arguments("""false || alog instruction retrieve skill/tdd""")]
	[Arguments("""echo hi; alog instruction retrieve skill/tdd""")]
	[Arguments("""
echo hi
alog instruction retrieve skill/tdd
""")]
	[Arguments("""A=1 B='x y' alog instruction retrieve skill/tdd""")]
	[Arguments("""env X=1 alog instruction retrieve skill/tdd""")]
	[Arguments("""env -i X=1 alog instruction retrieve skill/tdd""")]
	[Arguments("""timeout 5 alog instruction retrieve skill/tdd""")]
	[Arguments("""sudo alog instruction retrieve skill/tdd""")]
	[Arguments("""alog instruction retrieve skill/tdd | head -5""")]
	[Arguments("""x=$(alog instruction retrieve skill/tdd)""")]
	[Arguments("""echo "$(alog instruction retrieve skill/tdd)" """)]
	[Arguments("""(alog instruction retrieve skill/tdd)""")]
	[Arguments("""if true; then alog instruction retrieve skill/tdd; fi""")]
	[Arguments("""echo `alog instruction retrieve skill/tdd`""")]
	[Arguments("""echo `alog instruction retrieve skill/tdd`; echo done""")]
	[Arguments("""
alog instruction retrieve \
  skill/tdd
""")]
	[Arguments("""
alog \
  instruction retrieve \
  skill/tdd --json
""")]
	[Arguments("""
x=$((1<<2))
alog instruction retrieve skill/tdd
""")]
	[Arguments("""
(( x << 1 ))
alog instruction retrieve skill/tdd
""")]
	[Arguments("""alog instruction retrieve 2>/dev/null skill/tdd""")]
	[Arguments("""alog instruction retrieve --revision 3 skill/tdd""")]
	[Arguments("""alog tool instruction_retrieve '{"key":"skill/tdd"}'""")]
	[Arguments("""alog tool instruction_retrieve --json '{"key":"skill/tdd"}'""")]
	[Arguments("""alog tool instruction_retrieve "{\"key\":\"skill/tdd\"}" """)]
	[Arguments("""
alog tool instruction_retrieve - <<'EOF'
{"key":"skill/tdd"}
EOF
""")]
	[Arguments("""
alog tool instruction_retrieve - <<-EOF
	{"key":"skill/tdd"}
	EOF
""")]
	[Arguments("""alog tool instruction_retrieve - <<< '{"key":"skill/tdd"}'""")]
	[Arguments("""echo '{"key":"skill/tdd"}' | alog tool instruction_retrieve -""")]
	[Arguments("""echo '{"key":"skill/tdd"}' | tee x | alog tool instruction_retrieve -""")]
	[Arguments("""printf '{"key":"skill/tdd"}\n' | alog tool instruction_retrieve -""")]
	[Arguments("""printf '%s' '{"key":"skill/tdd"}' | alog tool instruction_retrieve -""")]
	[Arguments("""
cat <<'EOF' | alog tool instruction_retrieve -
{"key":"skill/tdd"}
EOF
""")]
	[Arguments("""alog tool instruction_retrieve '{"key":"skill/tdd"}' 2>&1""")]
	[Arguments("""alog tool instruction_retrieve '{"key":"skill/tdd"}' > out.json""")]
	[Arguments("""bash -c 'alog instruction retrieve skill/tdd'""")]
	[Arguments("""bash -lc "alog instruction retrieve skill/tdd" """)]
	[Arguments("""sh -c 'cd x && alog instruction retrieve skill/tdd'""")]
	[Arguments("""powershell -Command "alog instruction retrieve skill/tdd" """)]
	[Arguments("""pwsh -c "alog instruction retrieve skill/tdd" """)]
	[Arguments("""eval "alog instruction retrieve skill/tdd" """)]
	[Arguments("""
bash <<EOF
alog instruction retrieve skill/tdd
EOF
""")]
	public async Task A_call_of_alog_that_retrieves_a_skill_is_found(string commandLine)
	{
		await Assert.That(ShellCommands.SkillRetrievals(commandLine)).IsEquivalentTo(["tdd"]);
	}

	[Test]
	[Arguments("""echo alog instruction retrieve skill/tdd""")]
	[Arguments("""echo 'alog instruction retrieve skill/tdd'""")]
	[Arguments("""grep -r 'alog instruction retrieve skill/tdd' .""")]
	[Arguments("""git commit -m "Explain alog instruction retrieve skill/tdd" """)]
	[Arguments("""
cat > t.cs <<'EOF'
alog instruction retrieve skill/tdd
EOF
""")]
	[Arguments("""
cat > t.cs <<EOF
x; alog instruction retrieve skill/tdd
EOF
""")]
	[Arguments("""
cat <<'EOF'
alog tool instruction_retrieve '{"key":"skill/tdd"}'
EOF
""")]
	[Arguments("""bun -e "console.log('alog instruction retrieve skill/tdd')" """)]
	[Arguments("""# alog instruction retrieve skill/tdd""")]
	[Arguments("""echo x # alog instruction retrieve skill/tdd""")]
	[Arguments("""alogx instruction retrieve skill/tdd""")]
	[Arguments("""alog instruction read skill/tdd""")]
	[Arguments("""alog instruction retrieve agent/agent-logbook""")]
	[Arguments("""alog instruction retrieve skill/Bad_Name""")]
	[Arguments("""alog instruction retrieve skill/$NAME""")]
	[Arguments("""alog tool instruction_retrieve '{"key":"$KEY"}'""")]
	[Arguments("""alog tool instruction_retrieve '{"key":"agent/x"}'""")]
	[Arguments("""alog tool resource_list '{"key":"skill/tdd"}'""")]
	[Arguments("""echo '{"key":"skill/tdd"}' | alog tool resource_list -""")]
	[Arguments("""echo '{"key":"skill/tdd"}' | cat""")]
	[Arguments("""echo 'alog instruction retrieve skill/tdd' | tee log.txt""")]
	[Arguments("""printf '%s' "unterminated alog instruction retrieve skill/tdd""")]
	[Arguments("""bash -c 'echo alog instruction retrieve skill/tdd'""")]
	[Arguments("""eval "echo alog instruction retrieve skill/tdd" """)]
	[Arguments("""bash -c 'grep alog instruction retrieve skill/tdd file'""")]
	[Arguments("""echo `echo alog instruction retrieve skill/tdd`""")]
	[Arguments("""
bash <<'EOF'
cat <<'X'
alog instruction retrieve skill/tdd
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
		var commandLine = """alog instruction retrieve skill/plan && alog tool instruction_retrieve '{"key":"skill/tdd"}'""";
		var deep = string.Concat(Enumerable.Repeat("$(", 40)) + "alog instruction retrieve skill/x" + new string(')', 40);

		await Assert.That(ShellCommands.SkillRetrievals(commandLine)).IsEquivalentTo(["plan", "tdd"]);
		await Assert.That(ShellCommands.SkillRetrievals(deep).Count).IsLessThanOrEqualTo(1);
	}
}
