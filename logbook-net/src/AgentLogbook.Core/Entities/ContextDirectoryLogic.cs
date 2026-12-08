using System.Globalization;
using System.Text.RegularExpressions;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Entities;

/// <summary>
/// The merge and the filter of the context directory, from the TypeScript core. Both work on glossaries that the store has read, so they
/// have no storage. The sort order of labels is the culture-aware order of the invariant culture, as the TypeScript <c>localeCompare</c> sorts.
/// </summary>
public static partial class ContextDirectoryLogic
{
	/// <summary>Merges the shared glossary and the initiative glossaries into one directory of terms.</summary>
	public static ContextDirectory Merge(ContextDetails shared, IReadOnlyList<ContextDetails> initiatives)
	{
		ArgumentNullException.ThrowIfNull(shared);
		ArgumentNullException.ThrowIfNull(initiatives);

		var order = new List<string>();
		var entries = new Dictionary<string, MutableTerm>(StringComparer.Ordinal);
		foreach (var details in new[] { shared }.Concat(initiatives))
		{
			foreach (var term in details.Terms)
			{
				var key = term.Term.ToLowerInvariant();
				var source = new ContextDirectoryTermSource(
					details.Context.Key,
					details.Context.Title,
					details.Context.ScopeKind,
					details.Context.ScopeEntityId,
					details.Context.ScopeLabel,
					term.Definition,
					[.. term.Avoid],
					term.UpdatedAt);
				if (!entries.TryGetValue(key, out var existing))
				{
					order.Add(key);
					entries[key] = new MutableTerm(term.Term, [source], IsShared(details.Context.ScopeKind));
					continue;
				}

				existing.Sources.Add(source);
				existing.HasSharedSource |= IsShared(details.Context.ScopeKind);
				if (Compare(term.Term, existing.Term) < 0)
				{
					existing.Term = term.Term;
				}
			}
		}

		var terms = order
			.Select(key => entries[key])
			.Select(entry => new ContextDirectoryTerm(
				entry.Term,
				[.. entry.Sources.OrderBy(source => source, Comparer<ContextDirectoryTermSource>.Create(CompareSources))],
				entry.HasSharedSource,
				entry.Sources.Count > 1,
				HasConflictingDefinitions(entry.Sources)))
			.OrderBy(entry => entry.Term, Comparer<string>.Create(Compare))
			.ToList();
		return new ContextDirectory(shared, initiatives, terms, [.. terms.Where(entry => entry.HasDuplicates).Select(entry => entry.Term)]);
	}

	/// <summary>Filters a merged directory by a query, a view and the conflicts-only flag.</summary>
	public static QueryContextDirectoryResult Filter(ContextDirectory directory, bool? conflictsOnly, string? query, string? view)
	{
		ArgumentNullException.ThrowIfNull(directory);

		var selectedView = view ?? "all";
		var selectedQuery = query is null ? string.Empty : Core.Entities.JavaScriptWhiteSpace.Trim(query);
		var onlyConflicts = conflictsOnly ?? false;
		var normalizedQuery = selectedQuery.ToLowerInvariant();

		var shared = selectedView == "initiatives" ? null : FilterDetails(directory.Shared, normalizedQuery);
		var initiatives = selectedView == "global"
			? []
			: directory.Initiatives.Select(details => FilterDetails(details, normalizedQuery)).OfType<ContextDetails>().ToList();
		var terms = directory.Terms.Select(entry => FilterTerm(entry, normalizedQuery, selectedView)).OfType<ContextDirectoryTerm>().ToList();
		if (onlyConflicts)
		{
			terms = [.. terms.Where(entry => entry.HasDuplicates)];
		}

		return new QueryContextDirectoryResult(
			shared, initiatives, terms, [.. terms.Where(entry => entry.HasDuplicates).Select(entry => entry.Term)], selectedQuery, selectedView, onlyConflicts);
	}

	private static ContextDetails? FilterDetails(ContextDetails details, string normalizedQuery)
	{
		if (normalizedQuery.Length == 0)
		{
			return details;
		}

		var contextMatches = Matches($"{details.Context.Key} {details.Context.ScopeLabel} {details.Context.Summary} {details.Context.Title}", normalizedQuery);
		var terms = details.Terms.Where(term => Matches(string.Join(' ', new[] { term.Term, term.Definition }.Concat(term.Avoid)), normalizedQuery)).ToList();
		if (!contextMatches && terms.Count == 0)
		{
			return null;
		}

		return new ContextDetails(details.Context with { Summary = contextMatches ? details.Context.Summary : string.Empty }, terms);
	}

	private static ContextDirectoryTerm? FilterTerm(ContextDirectoryTerm entry, string normalizedQuery, string view)
	{
		var sources = entry.Sources.Where(source =>
		{
			if (view == "global" && !IsShared(source.ScopeKind))
			{
				return false;
			}

			if (view == "initiatives" && IsShared(source.ScopeKind))
			{
				return false;
			}

			return normalizedQuery.Length == 0
				|| Matches(string.Join(' ', new[] { entry.Term, source.ScopeLabel, source.ContextTitle, source.Definition }.Concat(source.Avoid)), normalizedQuery);
		}).ToList();
		return sources.Count == 0
			? null
			: new ContextDirectoryTerm(entry.Term, sources, sources.Any(source => IsShared(source.ScopeKind)), sources.Count > 1, HasConflictingDefinitions(sources));
	}

	/// <summary>True when every token of the query is the start of a token of the text. A token is a run of lower-case letters and digits.</summary>
	private static bool Matches(string text, string normalizedQuery)
	{
		var queryTokens = Tokenize(normalizedQuery);
		if (queryTokens.Count == 0)
		{
			return true;
		}

		var textTokens = Tokenize(text);
		return queryTokens.All(queryToken => textTokens.Any(textToken => textToken.StartsWith(queryToken, StringComparison.Ordinal)));
	}

	private static List<string> Tokenize(string text) =>
		[.. NonAlphanumeric().Split(text.ToLowerInvariant()).Where(token => token.Length > 0)];

	private static bool HasConflictingDefinitions(IEnumerable<ContextDirectoryTermSource> sources) =>
		sources.Select(source => JavaScriptWhiteSpace.Trim(source.Definition).ToLowerInvariant()).Where(definition => definition.Length > 0).Distinct(StringComparer.Ordinal).Count() > 1;

	private static int CompareSources(ContextDirectoryTermSource left, ContextDirectoryTermSource right)
	{
		if (left.ScopeKind != right.ScopeKind)
		{
			return IsShared(left.ScopeKind) ? -1 : 1;
		}

		return left.ScopeLabel != right.ScopeLabel ? Compare(left.ScopeLabel, right.ScopeLabel) : Compare(left.ContextKey, right.ContextKey);
	}

#pragma warning disable CA1309 // The directory sorts as the TypeScript localeCompare sorts, with the culture rules.
	private static int Compare(string left, string right) => string.Compare(left, right, CultureInfo.InvariantCulture, CompareOptions.None);
#pragma warning restore CA1309

	private static bool IsShared(string scopeKind) => scopeKind is "default" or "project";

	[GeneratedRegex("[^a-z0-9]+")]
	private static partial Regex NonAlphanumeric();

	private sealed class MutableTerm(string term, List<ContextDirectoryTermSource> sources, bool hasSharedSource)
	{
		public string Term { get; set; } = term;

		public List<ContextDirectoryTermSource> Sources { get; } = sources;

		public bool HasSharedSource { get; set; } = hasSharedSource;
	}
}
