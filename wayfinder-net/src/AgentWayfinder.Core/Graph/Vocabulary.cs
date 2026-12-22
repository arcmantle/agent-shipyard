using System.Globalization;

namespace AgentWayfinder.Core.Graph;

public readonly record struct EndpointRule(string Source, string Target);

public sealed record RelationDefinition(string Kind, IReadOnlyList<EndpointRule> Endpoints);

public sealed record VocabularyDefinition(
	IReadOnlyList<string> NodeKinds,
	IReadOnlyList<RelationDefinition> Relations);

public static class ValidationCode
{
	public const string UnknownNodeKind = "unknown_node_kind";
	public const string UnknownRelationKind = "unknown_relation_kind";
	public const string InvalidRelationEndpoint = "invalid_relation_endpoint";
	public const string MissingSourceNode = "missing_source_node";
	public const string MissingTargetNode = "missing_target_node";
	public const string DuplicateNodeId = "duplicate_node_id";
	public const string EmptyNodeId = "empty_node_id";
	public const string EmptyNodeKind = "empty_node_kind";
	public const string DuplicateNodeKind = "duplicate_node_kind";
	public const string EmptyRelationKind = "empty_relation_kind";
	public const string DuplicateRelationKind = "duplicate_relation_kind";
	public const string EmptyRelationEndpoints = "empty_relation_endpoints";
	public const string MissingFactEvidence = "missing_fact_evidence";
	public const string InvalidFactConfidence = "invalid_fact_confidence";
	public const string InvalidSourceSpan = "invalid_source_span";
}

public sealed class GraphValidationException : Exception
{
	public GraphValidationException()
	{
		Code = string.Empty;
		Detail = string.Empty;
	}

	public GraphValidationException(string message)
		: base(message)
	{
		Code = string.Empty;
		Detail = message;
	}

	public GraphValidationException(string message, Exception innerException)
		: base(message, innerException)
	{
		Code = string.Empty;
		Detail = message;
	}

	public GraphValidationException(string code, string detail)
		: base($"graph validation failed: {code}: {detail}")
	{
		Code = code;
		Detail = detail;
	}

	public string Code { get; }

	public string Detail { get; }
}

public sealed class Vocabulary
{
	private readonly HashSet<string> _nodeKinds;
	private readonly Dictionary<string, RelationDefinition> _relations;

	private Vocabulary(
		HashSet<string> nodeKinds,
		Dictionary<string, RelationDefinition> relations)
	{
		_nodeKinds = nodeKinds;
		_relations = relations;
	}

	public IReadOnlyCollection<string> NodeKinds => _nodeKinds;

	public IReadOnlyDictionary<string, RelationDefinition> Relations => _relations;

	public static Vocabulary Create(VocabularyDefinition definition)
	{
		ArgumentNullException.ThrowIfNull(definition);

		var nodeKinds = new HashSet<string>(definition.NodeKinds.Count, StringComparer.Ordinal);
		for (var i = 0; i < definition.NodeKinds.Count; i++)
		{
			var kind = definition.NodeKinds[i];
			if (string.IsNullOrEmpty(kind))
			{
				throw new GraphValidationException(ValidationCode.EmptyNodeKind, "node kind is empty");
			}
			if (!nodeKinds.Add(kind))
			{
				throw new GraphValidationException(ValidationCode.DuplicateNodeKind, $"node kind \"{kind}\" is duplicated");
			}
		}

		var relations = new Dictionary<string, RelationDefinition>(definition.Relations.Count, StringComparer.Ordinal);
		for (var i = 0; i < definition.Relations.Count; i++)
		{
			var relation = definition.Relations[i];
			if (string.IsNullOrEmpty(relation.Kind))
			{
				throw new GraphValidationException(ValidationCode.EmptyRelationKind, "relation kind is empty");
			}
			if (relations.ContainsKey(relation.Kind))
			{
				throw new GraphValidationException(ValidationCode.DuplicateRelationKind, $"relation kind \"{relation.Kind}\" is duplicated");
			}
			if (relation.Endpoints.Count == 0)
			{
				throw new GraphValidationException(ValidationCode.EmptyRelationEndpoints, $"relation \"{relation.Kind}\" has no endpoint rules");
			}
			for (var j = 0; j < relation.Endpoints.Count; j++)
			{
				var endpoint = relation.Endpoints[j];
				if (!nodeKinds.Contains(endpoint.Source))
				{
					throw new GraphValidationException(ValidationCode.UnknownNodeKind, $"relation \"{relation.Kind}\" has unregistered source kind \"{endpoint.Source}\"");
				}
				if (!nodeKinds.Contains(endpoint.Target))
				{
					throw new GraphValidationException(ValidationCode.UnknownNodeKind, $"relation \"{relation.Kind}\" has unregistered target kind \"{endpoint.Target}\"");
				}
			}

			relations[relation.Kind] = relation;
		}

		return new Vocabulary(nodeKinds, relations);
	}

	public static Vocabulary CreateLanguageVocabulary(string name, IReadOnlyList<string> declarationKinds)
	{
		ArgumentException.ThrowIfNullOrEmpty(name);
		ArgumentNullException.ThrowIfNull(declarationKinds);

		var prefix = name + ":";
		var nodeKinds = new List<string>(3 + declarationKinds.Count)
		{
			"project",
			"file",
			"symbol",
		};

		for (var i = 0; i < declarationKinds.Count; i++)
		{
			var kind = declarationKinds[i];
			if (!kind.StartsWith(prefix, StringComparison.Ordinal))
			{
				throw new ArgumentException($"extractor \"{name}\" declaration kind \"{kind}\" must use the \"{prefix}\" prefix", nameof(declarationKinds));
			}
			nodeKinds.Add(kind);
		}

		var declarationEndpoints = new List<EndpointRule>(declarationKinds.Count + (declarationKinds.Count * declarationKinds.Count));
		for (var i = 0; i < declarationKinds.Count; i++)
		{
			declarationEndpoints.Add(new EndpointRule("file", declarationKinds[i]));
		}
		for (var i = 0; i < declarationKinds.Count; i++)
		{
			for (var j = 0; j < declarationKinds.Count; j++)
			{
				declarationEndpoints.Add(new EndpointRule(declarationKinds[i], declarationKinds[j]));
			}
		}

		return Create(new VocabularyDefinition(
			nodeKinds,
			[
				new RelationDefinition("contains", [new EndpointRule("project", "file")]),
				new RelationDefinition("defines", declarationEndpoints),
				new RelationDefinition("references", declarationEndpoints),
				new RelationDefinition(prefix + "calls", declarationEndpoints),
			]));
	}

	public void Validate(Facts facts)
	{
		var nodes = facts.Nodes;
		var nodeKindsById = new Dictionary<string, string>(nodes.Count, StringComparer.Ordinal);
		for (var i = 0; i < nodes.Count; i++)
		{
			var node = nodes[i];
			if (string.IsNullOrEmpty(node.Id))
			{
				throw new GraphValidationException(ValidationCode.EmptyNodeId, "node ID is empty");
			}
			if (!_nodeKinds.Contains(node.Kind))
			{
				throw new GraphValidationException(ValidationCode.UnknownNodeKind, $"node \"{node.Id}\" has unregistered kind \"{node.Kind}\"");
			}
			ValidateEvidence(node.Evidence);
			if (!nodeKindsById.TryAdd(node.Id, node.Kind))
			{
				throw new GraphValidationException(ValidationCode.DuplicateNodeId, $"node ID \"{node.Id}\" is duplicated");
			}
		}

		var edges = facts.Edges;
		for (var i = 0; i < edges.Count; i++)
		{
			var edge = edges[i];
			if (!_relations.TryGetValue(edge.Relation, out var relation))
			{
				throw new GraphValidationException(ValidationCode.UnknownRelationKind, $"edge \"{edge.SourceId}\" -> \"{edge.TargetId}\" has unregistered relation \"{edge.Relation}\"");
			}
			ValidateEvidence(edge.Evidence);

			if (!nodeKindsById.TryGetValue(edge.SourceId, out var sourceKind))
			{
				throw new GraphValidationException(ValidationCode.MissingSourceNode, $"edge source \"{edge.SourceId}\" does not exist");
			}
			if (!nodeKindsById.TryGetValue(edge.TargetId, out var targetKind))
			{
				throw new GraphValidationException(ValidationCode.MissingTargetNode, $"edge target \"{edge.TargetId}\" does not exist");
			}

			var endpointAllowed = false;
			for (var j = 0; j < relation.Endpoints.Count; j++)
			{
				var endpoint = relation.Endpoints[j];
				if (string.Equals(endpoint.Source, sourceKind, StringComparison.Ordinal) &&
					string.Equals(endpoint.Target, targetKind, StringComparison.Ordinal))
				{
					endpointAllowed = true;
					break;
				}
			}

			if (!endpointAllowed)
			{
				throw new GraphValidationException(
					ValidationCode.InvalidRelationEndpoint,
					string.Create(
						CultureInfo.InvariantCulture,
						$"relation \"{edge.Relation}\" does not permit \"{sourceKind}\" -> \"{targetKind}\" at {edge.Evidence.Span.Path}:{edge.Evidence.Span.StartLine}:{edge.Evidence.Span.StartColumn}"));
			}
		}
	}

	public static void ValidateEvidence(FactEvidence evidence)
	{
		if (string.IsNullOrEmpty(evidence.Span.Path) ||
			evidence.Span.StartLine < 1 ||
			evidence.Span.StartColumn < 1 ||
			evidence.Span.EndLine < 1 ||
			evidence.Span.EndColumn < 1 ||
			string.IsNullOrEmpty(evidence.FileHash) ||
			string.IsNullOrEmpty(evidence.Extractor) ||
			string.IsNullOrEmpty(evidence.Provenance))
		{
			throw new GraphValidationException(ValidationCode.MissingFactEvidence, "fact evidence is incomplete");
		}

		if (evidence.Span.StartLine > evidence.Span.EndLine ||
			(evidence.Span.StartLine == evidence.Span.EndLine && evidence.Span.StartColumn > evidence.Span.EndColumn))
		{
			throw new GraphValidationException(ValidationCode.InvalidSourceSpan, "source span starts after it ends");
		}

		if (!Confidence.IsValid(evidence.Confidence))
		{
			throw new GraphValidationException(ValidationCode.InvalidFactConfidence, $"fact evidence has unsupported confidence \"{evidence.Confidence}\"");
		}
	}
}
