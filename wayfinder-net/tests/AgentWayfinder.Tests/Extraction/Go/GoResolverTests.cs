using System.Text;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Extraction.Go;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Tests.Extraction.Go;

public sealed class GoResolverTests
{
	private static Contribution Extract(string path, string contents, string projectId = "project:fixture") =>
		GoExtractor.Extract(new SourceInput(projectId, path, Encoding.UTF8.GetBytes(contents), OmitCatalogUnits: true));

	private static ResolverFileView FileView(Dictionary<string, string> files, string projectRoot = ".")
	{
		var map = new Dictionary<string, byte[]>(files.Count, StringComparer.Ordinal);
		foreach (var pair in files)
		{
			map[pair.Key] = Encoding.UTF8.GetBytes(pair.Value);
		}
		return ResolverFileView.Create(projectRoot, map);
	}

	private static string FindNodeId(Facts facts, string kind, string label) =>
		facts.Nodes.Single(n => n.Kind == kind && n.Label == label).Id;

	private static string FindNodeIdBySpan(Facts facts, string kind, string label, Span span) =>
		facts.Nodes.Single(n => n.Kind == kind && n.Label == label && n.Evidence.Span == span).Id;

	private static bool HasEdge(Facts facts, string sourceId, string targetId, string relation) =>
		facts.Edges.Any(e => e.SourceId == sourceId && e.TargetId == targetId && e.Relation == relation);

	private static bool HasCallEdgeFrom(Facts facts, string sourceId) =>
		facts.Edges.Any(e => e.SourceId == sourceId && e.Relation == GoKinds.CallsRelation);

	[Test]
	public async Task ResolveWorkspace_AddsCallFactForLocalFunctionValue()
	{
		var contribution = Extract(
			"src/main.go",
			"package fixture\n\nfunc main() {\n\tcallback := func() {}\n\tcallback()\n}\n");

		var resolution = GoResolver.ResolveWorkspace([contribution]);
		var mainId = FindNodeId(contribution.Facts, GoKinds.FunctionNodeKind, "main");
		var callbackId = FindNodeId(contribution.Facts, GoKinds.VariableNodeKind, "callback");
		await Assert.That(HasEdge(resolution.Facts, mainId, callbackId, GoKinds.CallsRelation)).IsTrue();
	}

	[Test]
	public async Task ResolveWorkspace_DoesNotAddCallFactForNonFunctionValue()
	{
		var contribution = Extract(
			"src/main.go",
			"package fixture\n\nfunc main() {\n\tvalue := 1\n\tvalue()\n}\n");

		var resolution = GoResolver.ResolveWorkspace([contribution]);
		var mainId = FindNodeId(contribution.Facts, GoKinds.FunctionNodeKind, "main");
		var valueId = FindNodeId(contribution.Facts, GoKinds.VariableNodeKind, "value");
		await Assert.That(HasEdge(resolution.Facts, mainId, valueId, GoKinds.CallsRelation)).IsFalse();
	}

	[Test]
	public async Task ResolvePageAsync_PreservesLocalCallFacts()
	{
		var contribution = Extract(
			"src/main.go",
			"package fixture\n\nfunc helper() int { return 1 }\n\nfunc main() int {\n\treturn helper()\n}\n");

		var resolution = await GoResolver.ResolvePageAsync(
			[contribution],
			"project:fixture",
			new PageResolverIndexFixture(),
			null,
			CancellationToken.None);

		var helperId = FindNodeId(contribution.Facts, GoKinds.FunctionNodeKind, "helper");
		var mainId = FindNodeId(contribution.Facts, GoKinds.FunctionNodeKind, "main");
		await Assert.That(HasEdge(resolution.Facts, mainId, helperId, GoKinds.CallsRelation)).IsTrue();
	}

	[Test]
	public async Task ResolveWorkspace_ResolvesLocalMethodSelectorCalls()
	{
		var contribution = Extract(
			"src/store.go",
			"package fixture\n\ntype Store struct{}\n\nfunc (Store) LookupNodes() {}\n\nfunc run(store Store) { store.LookupNodes() }\n");

		var resolution = GoResolver.ResolveWorkspace([contribution]);
		var runId = FindNodeId(contribution.Facts, GoKinds.FunctionNodeKind, "run");
		var methodId = FindNodeId(contribution.Facts, GoKinds.MethodNodeKind, "LookupNodes");
		await Assert.That(HasEdge(resolution.Facts, runId, methodId, GoKinds.CallsRelation)).IsTrue();
	}

	[Test]
	public async Task Resolvers_ResolveMethodSelectorCallsByReceiverType()
	{
		var contribution = Extract(
			"src/methods.go",
			"package fixture\n\ntype Alpha struct{}\ntype Beta struct{}\n\nfunc (Alpha) Run() {}\nfunc (*Beta) Run() {}\n\nfunc invoke() {\n\talpha := Alpha{}\n\tbeta := &Beta{}\n\talpha.Run()\n\tbeta.Run()\n}\n");

		var invokeId = FindNodeId(contribution.Facts, GoKinds.FunctionNodeKind, "invoke");
		var alphaRunId = FindNodeIdBySpan(contribution.Facts, GoKinds.MethodNodeKind, "Run", new Span("src/methods.go", 6, 1, 6, 22));
		var betaRunId = FindNodeIdBySpan(contribution.Facts, GoKinds.MethodNodeKind, "Run", new Span("src/methods.go", 7, 1, 7, 22));

		var workspaceRes = GoResolver.ResolveWorkspace([contribution]);
		var pageRes = await GoResolver.ResolvePageAsync(
			[contribution],
			"project:fixture",
			new PageResolverIndexFixture(),
			null,
			CancellationToken.None);

		foreach (var resolution in new[] { workspaceRes, pageRes })
		{
			await Assert.That(HasEdge(resolution.Facts, invokeId, alphaRunId, GoKinds.CallsRelation)).IsTrue();
			await Assert.That(HasEdge(resolution.Facts, invokeId, betaRunId, GoKinds.CallsRelation)).IsTrue();
			var callCount = resolution.Facts.Edges.Count(e => e.SourceId == invokeId && e.Relation == GoKinds.CallsRelation);
			await Assert.That(callCount).IsEqualTo(2);
		}
	}

	[Test]
	public async Task ResolveWorkspace_ReportsUnsupportedLocalMethodReceiver()
	{
		var contribution = Extract(
			"src/methods.go",
			"package fixture\n\ntype Store struct{}\n\nfunc (Store) Run() {}\n\nfunc source() any { return nil }\n\nfunc invoke() {\n\tvalue := source()\n\tvalue.Run()\n}\n");

		var resolution = GoResolver.ResolveWorkspace([contribution]);
		var invokeId = FindNodeId(contribution.Facts, GoKinds.FunctionNodeKind, "invoke");
		var storeRunId = FindNodeId(contribution.Facts, GoKinds.MethodNodeKind, "Run");

		await Assert.That(HasEdge(resolution.Facts, invokeId, storeRunId, GoKinds.CallsRelation)).IsFalse();
		await Assert.That(resolution.Diagnostics.Any(d =>
			d.Message == "Go call \"value.Run\" from \"src/methods.go\" is unsupported or ambiguous")).IsTrue();
	}

	[Test]
	public async Task ResolveWorkspace_ResolvesModuleLocalImport()
	{
		var helper = Extract("internal/helper/helper.go", "package helper\n\nconst DefaultLimit = 10\n\nfunc Help() {}\n");
		var main = Extract("cmd/main.go", "package main\n\nimport \"example.com/fixture/internal/helper\"\n\nfunc Main() { helper.Help() }\n");
		var view = FileView(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["go.mod"] = "module example.com/fixture\n",
		});

		var extractor = new GoExtractor();
		var resolution = extractor.ResolveWorkspace([main, helper], view);

		var mainFileId = FindNodeId(main.Facts, "file", "cmd/main.go");
		var helperFileId = FindNodeId(helper.Facts, "file", "internal/helper/helper.go");
		var helperId = FindNodeId(helper.Facts, GoKinds.FunctionNodeKind, "Help");
		var defaultLimitId = FindNodeId(helper.Facts, GoKinds.ConstantNodeKind, "DefaultLimit");

		await Assert.That(HasEdge(resolution.Facts, mainFileId, helperFileId, GoKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(HasEdge(resolution.Facts, mainFileId, helperId, GoKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(HasEdge(resolution.Facts, mainFileId, defaultLimitId, GoKinds.ImportsFromRelation)).IsTrue();
	}

	[Test]
	public async Task ResolveWorkspace_ResolvesReplacementModule()
	{
		var helper = Extract("third_party/helper/api/helper.go", "package api\n\nfunc Help() {}\n");
		var main = Extract("cmd/main.go", "package main\n\nimport \"example.com/helper/api\"\n\nfunc Main() { api.Help() }\n");
		var view = FileView(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["go.mod"] = "module example.com/fixture\n\nreplace example.com/helper => ./third_party/helper\n",
		});

		var resolution = GoResolver.ResolveWorkspace([main, helper], view);
		var mainId = FindNodeId(main.Facts, GoKinds.FunctionNodeKind, "Main");
		var helperId = FindNodeId(helper.Facts, GoKinds.FunctionNodeKind, "Help");
		await Assert.That(HasEdge(resolution.Facts, mainId, helperId, GoKinds.CallsRelation)).IsTrue();
	}

	[Test]
	public async Task ResolveWorkspace_ResolvesBlockReplacementModule()
	{
		var helper = Extract("third_party/helper/api/helper.go", "package api\n\nfunc Help() {}\n");
		var main = Extract("cmd/main.go", "package main\n\nimport \"example.com/helper/api\"\n\nfunc Main() { api.Help() }\n");
		var view = FileView(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["go.mod"] = "module example.com/fixture\n\nreplace (\n\texample.com/other => example.com/remote v1.2.3\n\texample.com/helper v0.1.0 => ./third_party/helper // local replacement\n)\n",
		});

		var resolution = GoResolver.ResolveWorkspace([main, helper], view);
		var mainId = FindNodeId(main.Facts, GoKinds.FunctionNodeKind, "Main");
		var helperId = FindNodeId(helper.Facts, GoKinds.FunctionNodeKind, "Help");
		await Assert.That(HasEdge(resolution.Facts, mainId, helperId, GoKinds.CallsRelation)).IsTrue();
	}

	[Test]
	public async Task ResolvePageAsync_ResolvesWorkspaceMember()
	{
		var helper = Extract("modules/helper/api/helper.go", "package api\n\nfunc Help() {}\n");
		var main = Extract("cmd/main.go", "package main\n\nimport \"example.com/helper/api\"\n\nfunc Main() { api.Help() }\n");
		var view = FileView(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["go.mod"] = "module example.com/fixture\n",
			["go.work"] = "go 1.27\n\nuse ./modules/helper\n",
			["modules/helper/go.mod"] = "module example.com/helper\n",
		});

		var index = new PageResolverIndexFixture();
		index.AddPackage("modules/helper/api", helper);

		var extractor = new GoExtractor();
		var resolution = await extractor.ResolvePageAsync([main], "project:fixture", index, view, CancellationToken.None);
		var mainId = FindNodeId(main.Facts, GoKinds.FunctionNodeKind, "Main");
		var helperId = FindNodeId(helper.Facts, GoKinds.FunctionNodeKind, "Help");
		await Assert.That(HasEdge(resolution.Facts, mainId, helperId, GoKinds.CallsRelation)).IsTrue();
	}

	[Test]
	public async Task ResolvePageAsync_UsesResolverIndexForCrossPageImport()
	{
		var helper = Extract("internal/helper/helper.go", "package helper\n\nfunc Help() {}\n");
		var main = Extract("cmd/main.go", "package main\n\nimport \"example.com/fixture/internal/helper\"\n\nfunc Main() { helper.Help() }\n");
		var view = FileView(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["go.mod"] = "module example.com/fixture\n",
		});

		var index = new PageResolverIndexFixture();
		index.AddPackage("internal/helper", helper);

		var resolution = await GoResolver.ResolvePageAsync([main], "project:fixture", index, view, CancellationToken.None);
		var mainFileId = FindNodeId(main.Facts, "file", "cmd/main.go");
		var helperFileId = FindNodeId(helper.Facts, "file", "internal/helper/helper.go");
		var helperId = FindNodeId(helper.Facts, GoKinds.FunctionNodeKind, "Help");

		await Assert.That(HasEdge(resolution.Facts, mainFileId, helperFileId, GoKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(HasEdge(resolution.Facts, mainFileId, helperId, GoKinds.ImportsFromRelation)).IsTrue();
	}

	[Test]
	public async Task ResolvePageAsync_UsesResolverIndexForCrossPagePackageCall()
	{
		var helper = Extract("internal/helper/helper.go", "package helper\n\nfunc Help() {}\n");
		var main = Extract("cmd/main.go", "package main\n\nimport \"example.com/fixture/internal/helper\"\n\nfunc Main() { helper.Help() }\n");
		var view = FileView(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["go.mod"] = "module example.com/fixture\n",
		});

		var index = new PageResolverIndexFixture();
		index.AddPackage("internal/helper", helper);

		var resolution = await GoResolver.ResolvePageAsync([main], "project:fixture", index, view, CancellationToken.None);
		var mainId = FindNodeId(main.Facts, GoKinds.FunctionNodeKind, "Main");
		var helperId = FindNodeId(helper.Facts, GoKinds.FunctionNodeKind, "Help");

		await Assert.That(HasEdge(resolution.Facts, mainId, helperId, GoKinds.CallsRelation)).IsTrue();
		await Assert.That(index.PackagePageReads).IsEqualTo(2);
	}

	[Test]
	public async Task ResolvePageAsync_UsesImportAliasForCrossPagePackageCall()
	{
		var helper = Extract("internal/support/support.go", "package support\n\nfunc Run() {}\n");
		var main = Extract("cmd/main.go", "package main\n\nimport helper \"example.com/fixture/internal/support\"\n\nfunc Main() { helper.Run() }\n");
		var view = FileView(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["go.mod"] = "module example.com/fixture\n",
		});

		var index = new PageResolverIndexFixture();
		index.AddPackage("internal/support", helper);

		var resolution = await GoResolver.ResolvePageAsync([main], "project:fixture", index, view, CancellationToken.None);
		var mainId = FindNodeId(main.Facts, GoKinds.FunctionNodeKind, "Main");
		var helperId = FindNodeId(helper.Facts, GoKinds.FunctionNodeKind, "Run");
		await Assert.That(HasEdge(resolution.Facts, mainId, helperId, GoKinds.CallsRelation)).IsTrue();
	}

	[Test]
	public async Task ResolvePageAsync_UsesResolverIndexForCrossPageInterfaceImplementation()
	{
		var contract = Extract("service/contract.go", "package service\n\ntype Runner interface {\n\tRun()\n}\n");
		var service = Extract("service/service.go", "package service\n\ntype Worker struct{}\n\nfunc (Worker) Run() {}\n");

		var index = new PageResolverIndexFixture();
		index.AddPackage("service", contract);
		index.AddPackage("service", service);

		var resolution = await GoResolver.ResolvePageAsync([service], "project:fixture", index, null, CancellationToken.None);
		var workerId = FindNodeId(service.Facts, GoKinds.StructNodeKind, "Worker");
		var runnerId = FindNodeId(contract.Facts, GoKinds.InterfaceNodeKind, "Runner");
		await Assert.That(HasEdge(resolution.Facts, workerId, runnerId, GoKinds.ImplementsRelation)).IsTrue();
	}

	[Test]
	public async Task ResolvePageAsync_UsesResolverIndexForCrossPageInterfaceEmbedding()
	{
		var baseIface = Extract("service/base.go", "package service\n\ntype Reader interface {\n\tRead()\n}\n");
		var combined = Extract("service/combined.go", "package service\n\ntype ReadWriter interface {\n\tReader\n\tWrite()\n}\n");

		var index = new PageResolverIndexFixture();
		index.AddPackage("service", baseIface);
		index.AddPackage("service", combined);

		var resolution = await GoResolver.ResolvePageAsync([combined], "project:fixture", index, null, CancellationToken.None);
		var readWriterId = FindNodeId(combined.Facts, GoKinds.InterfaceNodeKind, "ReadWriter");
		var readerId = FindNodeId(baseIface.Facts, GoKinds.InterfaceNodeKind, "Reader");
		await Assert.That(HasEdge(resolution.Facts, readWriterId, readerId, GoKinds.EmbedsRelation)).IsTrue();
	}

	[Test]
	public async Task ResolveWorkspace_AddsCrossFileInterfaceImplementation()
	{
		var contract = Extract("service/contract.go", "package service\n\ntype Runner interface {\n\tRun()\n}\n");
		var service = Extract("service/service.go", "package service\n\ntype Worker struct{}\n\nfunc (Worker) Run() {}\n");
		var view = FileView(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["go.mod"] = "module example.com/fixture\n",
		});

		var resolution = GoResolver.ResolveWorkspace([service, contract], view);
		var workerId = FindNodeId(service.Facts, GoKinds.StructNodeKind, "Worker");
		var runnerId = FindNodeId(contract.Facts, GoKinds.InterfaceNodeKind, "Runner");
		await Assert.That(HasEdge(resolution.Facts, workerId, runnerId, GoKinds.ImplementsRelation)).IsTrue();
	}

	[Test]
	public async Task ResolveWorkspace_AddsCrossFileInterfaceEmbedding()
	{
		var baseIface = Extract("service/base.go", "package service\n\ntype Reader interface {\n\tRead()\n}\n");
		var combined = Extract("service/combined.go", "package service\n\ntype ReadWriter interface {\n\tReader\n\tWrite()\n}\n");
		var view = FileView(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["go.mod"] = "module example.com/fixture\n",
		});

		var resolution = GoResolver.ResolveWorkspace([combined, baseIface], view);
		var readWriterId = FindNodeId(combined.Facts, GoKinds.InterfaceNodeKind, "ReadWriter");
		var readerId = FindNodeId(baseIface.Facts, GoKinds.InterfaceNodeKind, "Reader");
		await Assert.That(HasEdge(resolution.Facts, readWriterId, readerId, GoKinds.EmbedsRelation)).IsTrue();
	}

	[Test]
	public async Task ResolveWorkspace_AddsCrossFilePackageCall()
	{
		var helper = Extract("internal/helper/helper.go", "package helper\n\nfunc Help() {}\n");
		var main = Extract("cmd/main.go", "package main\n\nimport \"example.com/fixture/internal/helper\"\n\nfunc Main() { helper.Help() }\n");
		var view = FileView(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["go.mod"] = "module example.com/fixture\n",
		});

		var resolution = GoResolver.ResolveWorkspace([main, helper], view);
		var mainId = FindNodeId(main.Facts, GoKinds.FunctionNodeKind, "Main");
		var helperId = FindNodeId(helper.Facts, GoKinds.FunctionNodeKind, "Help");
		await Assert.That(HasEdge(resolution.Facts, mainId, helperId, GoKinds.CallsRelation)).IsTrue();
	}

	[Test]
	public async Task ResolveWorkspace_UsesImportAliasForPackageCall()
	{
		var helper = Extract("internal/support/support.go", "package support\n\nfunc Run() {}\n");
		var main = Extract("cmd/main.go", "package main\n\nimport helper \"example.com/fixture/internal/support\"\n\nfunc Main() { helper.Run() }\n");
		var view = FileView(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["go.mod"] = "module example.com/fixture\n",
		});

		var resolution = GoResolver.ResolveWorkspace([main, helper], view);
		var mainId = FindNodeId(main.Facts, GoKinds.FunctionNodeKind, "Main");
		var helperId = FindNodeId(helper.Facts, GoKinds.FunctionNodeKind, "Run");
		await Assert.That(HasEdge(resolution.Facts, mainId, helperId, GoKinds.CallsRelation)).IsTrue();
		await Assert.That(resolution.Diagnostics.Count).IsEqualTo(0);
	}

	[Test]
	public async Task ResolveWorkspace_UsesTargetPackageNameForPackageCall()
	{
		var helper = Extract("internal/package_name_differs/worker.go", "package worker\n\nfunc Run() {}\n");
		var main = Extract("cmd/main.go", "package main\n\nimport \"example.com/fixture/internal/package_name_differs\"\n\nfunc Main() { worker.Run() }\n");
		var view = FileView(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["go.mod"] = "module example.com/fixture\n",
		});

		var resolution = GoResolver.ResolveWorkspace([main, helper], view);
		var mainId = FindNodeId(main.Facts, GoKinds.FunctionNodeKind, "Main");
		var helperId = FindNodeId(helper.Facts, GoKinds.FunctionNodeKind, "Run");
		await Assert.That(HasEdge(resolution.Facts, mainId, helperId, GoKinds.CallsRelation)).IsTrue();
	}

	[Test]
	public async Task ResolveWorkspace_ReportsUnsupportedPackageTypeCall()
	{
		var helper = Extract("internal/helper/helper.go", "package helper\n\ntype Factory struct{}\n");
		var main = Extract("cmd/main.go", "package main\n\nimport \"example.com/fixture/internal/helper\"\n\nfunc Main() { helper.Factory() }\n");
		var view = FileView(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["go.mod"] = "module example.com/fixture\n",
		});

		var resolution = GoResolver.ResolveWorkspace([main, helper], view);
		var mainId = FindNodeId(main.Facts, GoKinds.FunctionNodeKind, "Main");
		await Assert.That(HasCallEdgeFrom(resolution.Facts, mainId)).IsFalse();
		await Assert.That(resolution.Diagnostics.Any(d =>
			d.Message == "Go call \"helper.Factory\" from \"cmd/main.go\" is unsupported or ambiguous")).IsTrue();
	}

	[Test]
	public async Task ResolveWorkspace_ReportsUnsupportedReceiverDispatch()
	{
		var service = Extract(
			"service/service.go",
			"package service\n\ntype Worker struct{}\n\nfunc (Worker) Run() {}\n\nfunc Start() {\n\tworker := Worker{}\n\tworker.Run()\n}\n");
		var view = FileView(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["go.mod"] = "module example.com/fixture\n",
		});

		var resolution = GoResolver.ResolveWorkspace([service], view);
		await Assert.That(resolution.Diagnostics.Any(d =>
			d.Message == "Go call \"worker.Run\" from \"service/service.go\" is unsupported or ambiguous")).IsTrue();
	}

	[Test]
	public async Task ResolveWorkspace_ReportsAmbiguousPackageCall()
	{
		var first = Extract("internal/helper/first.go", "package helper\n\nfunc Help() {}\n");
		var second = Extract("internal/helper/second.go", "package helper\n\nfunc Help() {}\n");
		var main = Extract("cmd/main.go", "package main\n\nimport \"example.com/fixture/internal/helper\"\n\nfunc Main() { helper.Help() }\n");
		var view = FileView(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["go.mod"] = "module example.com/fixture\n",
		});

		var resolution = GoResolver.ResolveWorkspace([main, first, second], view);
		var mainId = FindNodeId(main.Facts, GoKinds.FunctionNodeKind, "Main");
		await Assert.That(HasCallEdgeFrom(resolution.Facts, mainId)).IsFalse();
		await Assert.That(resolution.Diagnostics.Any(d =>
			d.Message == "Go call \"helper.Help\" from \"cmd/main.go\" is unsupported or ambiguous")).IsTrue();
	}

	[Test]
	public async Task ResolveWorkspace_KeepsExternalImportsOutOfLocalFacts()
	{
		var main = Extract("cmd/main.go", "package main\n\nimport \"fmt\"\n\nfunc Main() { fmt.Println(\"fixture\") }\n");
		var view = FileView(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["go.mod"] = "module example.com/fixture\n",
		});

		var resolution = GoResolver.ResolveWorkspace([main], view);
		await Assert.That(resolution.Facts.Edges.Count).IsEqualTo(0);
		await Assert.That(resolution.Diagnostics.Count).IsEqualTo(0);
	}

	[Test]
	public async Task ResolvePageAsync_KeepsExternalImportsOutOfLocalFacts()
	{
		var main = Extract("cmd/main.go", "package main\n\nimport \"fmt\"\n\nfunc Main() { fmt.Println(\"fixture\") }\n");
		var view = FileView(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["go.mod"] = "module example.com/fixture\n",
		});

		var resolution = await GoResolver.ResolvePageAsync([main], "project:fixture", new PageResolverIndexFixture(), view, CancellationToken.None);
		await Assert.That(resolution.Facts.Edges.Count).IsEqualTo(0);
		await Assert.That(resolution.Diagnostics.Count).IsEqualTo(0);
	}

	[Test]
	public async Task ResolveWorkspace_KeepsUnmappedExternalModuleOutOfLocalFacts()
	{
		var main = Extract("cmd/main.go", "package main\n\nimport \"example.com/external/helper\"\n\nfunc Main() { helper.Run() }\n");
		var view = FileView(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["go.mod"] = "module example.com/fixture\n",
		});

		var resolution = GoResolver.ResolveWorkspace([main], view);
		await Assert.That(resolution.Facts.Edges.Count).IsEqualTo(0);
		await Assert.That(resolution.Diagnostics.Count).IsEqualTo(0);
	}

	[Test]
	public async Task ResolveWorkspace_ReportsUnresolvedModuleLocalPackage()
	{
		var main = Extract("cmd/main.go", "package main\n\nimport \"example.com/fixture/missing\"\n");
		var view = FileView(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["go.mod"] = "module example.com/fixture\n",
		});

		var resolution = GoResolver.ResolveWorkspace([main], view);
		await Assert.That(resolution.Diagnostics.Any(d =>
			d.Message == "Go package \"example.com/fixture/missing\" from \"cmd/main.go\" is not indexed")).IsTrue();
	}

	private sealed class PageResolverIndexFixture : IResolverIndex
	{
		private readonly Dictionary<string, List<ResolverTarget>> _packages = new(StringComparer.Ordinal);

		public int PackagePageReads { get; private set; }

		public void AddPackage(string packagePath, Contribution contribution)
		{
			if (!_packages.TryGetValue(packagePath, out var list))
			{
				list = [];
				_packages[packagePath] = list;
			}
			list.Add(new ResolverTarget(
				"project:fixture",
				contribution.SourcePath,
				contribution.Metadata,
				contribution.Facts.Nodes,
				contribution.UnresolvedReferences,
				contribution.SymbolReferences,
				contribution.ExportedSurfaces,
				contribution.Diagnostics));
		}

		public ValueTask<(ResolverTarget? Target, bool Found)> TryGetResolverTargetAsync(
			ResolverTargetRequest request,
			CancellationToken cancellationToken) =>
			ValueTask.FromResult<(ResolverTarget?, bool)>((null, false));

		public ValueTask<IReadOnlyList<ResolverTarget>> GetResolverPackagePageAsync(
			ResolverPackagePageRequest request,
			CancellationToken cancellationToken)
		{
			PackagePageReads++;
			if (!_packages.TryGetValue(request.PackagePath, out var list))
			{
				return ValueTask.FromResult<IReadOnlyList<ResolverTarget>>([]);
			}

			var targets = new List<ResolverTarget>(request.Limit);
			for (var i = 0; i < list.Count; i++)
			{
				var target = list[i];
				if (StringComparer.Ordinal.Compare(target.SourcePath, request.AfterSourcePath) <= 0)
				{
					continue;
				}
				targets.Add(target);
				if (targets.Count == request.Limit)
				{
					break;
				}
			}

			return ValueTask.FromResult<IReadOnlyList<ResolverTarget>>(targets);
		}
	}
}
