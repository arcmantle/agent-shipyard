using System.Globalization;
using System.Text;

namespace AgentWayfinder.Core.Benchmarking;

public readonly record struct RealisticCorpusSpec(int SourceFiles);

public static class CorpusGenerator
{
	private const int RealisticImportFanIn = 4;

	public static CorpusSpec DefaultCorpusSpec { get; } = new(
		SourceFiles: 10000,
		FunctionsPerFile: 98,
		AdditionalFunctions: 9999,
		UncalledFunctions: 9996,
		ExtraSideEffectImport: true);

	public static CorpusSpec ExactScaleCorpusSpec(int sourceFiles)
	{
		if (sourceFiles < 4)
		{
			throw new ArgumentOutOfRangeException(
				nameof(sourceFiles),
				sourceFiles,
				"exact scale corpus requires at least 4 source files");
		}

		return new CorpusSpec(
			SourceFiles: sourceFiles,
			FunctionsPerFile: 98,
			AdditionalFunctions: sourceFiles - 1,
			UncalledFunctions: sourceFiles - 4,
			ExtraSideEffectImport: true);
	}

	public static RealisticCorpusSpec CreateRealisticCorpusSpec(int sourceFiles)
	{
		if (sourceFiles < 1)
		{
			throw new ArgumentOutOfRangeException(
				nameof(sourceFiles),
				sourceFiles,
				"realistic corpus requires at least 1 source file");
		}

		return new RealisticCorpusSpec(sourceFiles);
	}

	public static Corpus GenerateCorpus(string root, CorpusSpec specification, Action<int, int>? progress = null)
	{
		if (string.IsNullOrEmpty(root) ||
			specification.SourceFiles <= 0 ||
			specification.FunctionsPerFile <= 0 ||
			specification.AdditionalFunctions < 0 ||
			specification.UncalledFunctions < 0 ||
			specification.UncalledFunctions > specification.FunctionsPerFile + specification.AdditionalFunctions - 1)
		{
			throw new ArgumentException(
				"generate benchmark corpus: root, positive source file count, positive function count, and valid additional function settings are required",
				nameof(specification));
		}

		Directory.CreateDirectory(root);
		File.WriteAllText(
			Path.Combine(root, "package.json"),
			"{\"name\":\"agent-wayfinder-benchmark\",\"type\":\"module\"}");
		var srcDir = Path.Combine(root, "src");
		Directory.CreateDirectory(srcDir);

		var width = (specification.SourceFiles - 1).ToString(CultureInfo.InvariantCulture).Length;
		var builder = new StringBuilder(8192);

		for (var sourceIndex = 0; sourceIndex < specification.SourceFiles; sourceIndex++)
		{
			builder.Clear();
			AppendModuleContents(builder, sourceIndex, specification, width);
			var relativePath = ModuleRelativePath(sourceIndex, width);
			File.WriteAllText(
				Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)),
				builder.ToString());
			progress?.Invoke(sourceIndex + 1, specification.SourceFiles);
		}

		var firstModule = ModuleName(0, width);
		var secondIndex = Math.Min(1, specification.SourceFiles - 1);
		var secondModule = ModuleName(secondIndex, width);
		var entry = FunctionName(0, 0, width);
		var target = FunctionName(secondIndex, 0, width);
		var functionCount = (specification.SourceFiles * specification.FunctionsPerFile) + specification.AdditionalFunctions;
		var expectedEdges = (2 * functionCount) - specification.UncalledFunctions + (3 * specification.SourceFiles) - 3;
		if (specification.ExtraSideEffectImport && specification.SourceFiles >= 3)
		{
			expectedEdges++;
		}

		return new Corpus(
			SourceFiles: specification.SourceFiles,
			FunctionsPerFile: specification.FunctionsPerFile,
			FunctionCount: functionCount,
			ExpectedNodes: functionCount + specification.SourceFiles + 1,
			ExpectedEdges: expectedEdges,
			UpdatePath: ModuleRelativePath(0, width),
			QueryTerm: entry,
			PathSource: $"src/{firstModule}.ts::{entry}",
			PathTarget: $"src/{secondModule}.ts::{target}",
			ExplainTerm: entry);
	}

	public static Corpus GenerateRealisticCorpus(
		string root,
		RealisticCorpusSpec specification,
		Action<int, int>? progress = null)
	{
		if (string.IsNullOrEmpty(root) || specification.SourceFiles < 1)
		{
			throw new ArgumentException(
				"generate realistic benchmark corpus: root and a positive source file count are required",
				nameof(specification));
		}

		Directory.CreateDirectory(root);
		File.WriteAllText(
			Path.Combine(root, "package.json"),
			"{\"name\":\"agent-wayfinder-benchmark\",\"type\":\"module\"}");
		var srcDir = Path.Combine(root, "src");
		Directory.CreateDirectory(srcDir);

		var width = (specification.SourceFiles - 1).ToString(CultureInfo.InvariantCulture).Length;
		var builder = new StringBuilder(1024);

		for (var sourceIndex = 0; sourceIndex < specification.SourceFiles; sourceIndex++)
		{
			builder.Clear();
			AppendRealisticModuleContents(builder, sourceIndex, width);
			var relativePath = ModuleRelativePath(sourceIndex, width);
			File.WriteAllText(
				Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)),
				builder.ToString());
			progress?.Invoke(sourceIndex + 1, specification.SourceFiles);
		}

		var targetIndex = Math.Min(1, specification.SourceFiles - 1);
		var entry = FunctionName(0, 0, width);
		var targetEntry = FunctionName(targetIndex, 0, width);

		return new Corpus(
			SourceFiles: specification.SourceFiles,
			FunctionsPerFile: 0,
			FunctionCount: 0,
			ExpectedNodes: 0,
			ExpectedEdges: 0,
			UpdatePath: ModuleRelativePath(0, width),
			QueryTerm: entry,
			PathSource: $"src/{ModuleName(0, width)}.ts::{entry}",
			PathTarget: $"src/{ModuleName(targetIndex, width)}.ts::{targetEntry}",
			ExplainTerm: entry);
	}

	private static void AppendModuleContents(
		StringBuilder contents,
		int sourceIndex,
		CorpusSpec specification,
		int width)
	{
		if (sourceIndex + 1 < specification.SourceFiles)
		{
			var nextFunction = FunctionName(sourceIndex + 1, 0, width);
			contents.Append("import { ")
				.Append(nextFunction)
				.Append(" } from './")
				.Append(ModuleName(sourceIndex + 1, width))
				.Append("';\n");
		}

		if (sourceIndex == 0 && specification.ExtraSideEffectImport && specification.SourceFiles >= 3)
		{
			contents.Append("import './")
				.Append(ModuleName(2, width))
				.Append("';\n");
		}

		var functionCount = specification.FunctionsPerFile + DistributedCount(specification.AdditionalFunctions, specification.SourceFiles, sourceIndex);
		var uncalledFunctions = DistributedCount(specification.UncalledFunctions, specification.SourceFiles, sourceIndex);

		for (var functionIndex = 0; functionIndex < functionCount; functionIndex++)
		{
			var name = FunctionName(sourceIndex, functionIndex, width);
			contents.Append("export function ")
				.Append(name)
				.Append("(): number { return ");

			if (functionIndex >= functionCount - uncalledFunctions)
			{
				contents.Append('0');
			}
			else if (functionIndex > 0)
			{
				contents.Append(FunctionName(sourceIndex, functionIndex - 1, width)).Append("()");
			}
			else if (sourceIndex + 1 < specification.SourceFiles)
			{
				contents.Append(FunctionName(sourceIndex + 1, 0, width)).Append("()");
			}
			else
			{
				contents.Append('0');
			}

			contents.Append("; }\n");
		}
	}

	private static void AppendRealisticModuleContents(StringBuilder contents, int sourceIndex, int width)
	{
		var importCount = Math.Min(RealisticImportFanIn, sourceIndex);
		for (var offset = 1; offset <= importCount; offset++)
		{
			var importIndex = sourceIndex - offset;
			contents.Append("import { ")
				.Append(FunctionName(importIndex, 0, width))
				.Append(" } from './")
				.Append(ModuleName(importIndex, width))
				.Append("';\n");
		}
		if (importCount > 0)
		{
			contents.Append('\n');
		}

		var name = FunctionName(sourceIndex, 0, width);
		contents.Append("// Computes a derived value for this module.\n");
		contents.Append("export function ").Append(name).Append("(): number {\n");
		contents.Append("\tconst base = 1;\n");
		if (importCount > 0)
		{
			contents.Append("\treturn base + ").Append(FunctionName(sourceIndex - 1, 0, width)).Append("();\n");
		}
		else
		{
			contents.Append("\treturn base;\n");
		}
		contents.Append("}\n");

		if (sourceIndex % 3 == 0)
		{
			var className = RealisticDeclarationName("Cls", sourceIndex, width);
			contents.Append("\n// Wraps the module function behind a small service class.\n");
			contents.Append("export class ").Append(className).Append(" {\n");
			contents.Append("\trun(): number {\n");
			contents.Append("\t\treturn ").Append(name).Append("();\n");
			contents.Append("\t}\n");
			contents.Append("}\n");
		}
		if (sourceIndex % 5 == 0)
		{
			var interfaceName = RealisticDeclarationName("Iface", sourceIndex, width);
			contents.Append("\n// Describes the shape returned by this module.\n");
			contents.Append("export interface ").Append(interfaceName).Append(" {\n");
			contents.Append("\tvalue: number;\n");
			contents.Append("}\n");
		}
		if (sourceIndex % 7 == 0)
		{
			var typeName = RealisticDeclarationName("Type", sourceIndex, width);
			contents.Append("\n// Aliases the module's return shape.\n");
			contents.Append("export type ").Append(typeName).Append(" = { value: number };\n");
		}
		if (sourceIndex % 11 == 0)
		{
			var envName = RealisticDeclarationName("env", sourceIndex, width);
			contents.Append("\n// Reads a build-time environment value, as real bundler-targeted modules do.\n");
			contents.Append("export const ").Append(envName).Append(" = (import.meta.env.BASE_URL || '').replace(/\\/+$/, '');\n");
		}
	}

	private static int DistributedCount(int total, int buckets, int bucket)
	{
		var count = total / buckets;
		if (bucket < total % buckets)
		{
			count++;
		}
		return count;
	}

	private static string RealisticDeclarationName(string prefix, int sourceIndex, int width) =>
		prefix + sourceIndex.ToString(CultureInfo.InvariantCulture).PadLeft(width, '0');

	private static string ModuleRelativePath(int sourceIndex, int width) =>
		"src/" + ModuleName(sourceIndex, width) + ".ts";

	private static string ModuleName(int sourceIndex, int width) =>
		"module-" + sourceIndex.ToString(CultureInfo.InvariantCulture).PadLeft(width, '0');

	private static string FunctionName(int sourceIndex, int functionIndex, int width) =>
		string.Create(
			CultureInfo.InvariantCulture,
			$"function_{sourceIndex.ToString(CultureInfo.InvariantCulture).PadLeft(width, '0')}_{functionIndex:D3}");
}
