using System.Text;
using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Tests.Catalog;

public sealed class CatalogSynopsisGeneratorTests
{
	[Test]
	public async Task GenerateDeterministicSynopsis_FormatsOwnerCommentsSignatureAndIdentifiers()
	{
		var unit = new CatalogUnit(
			NodeId: "csharp:method:auth:1",
			Name: "ValidateAccessToken",
			Kind: "csharp:method",
			Owner: "TokenService",
			Signature: "public bool ValidateAccessToken(string token)",
			DeclarationSource: "public bool ValidateAccessToken(string token) { return token.Length > 0; }",
			Comments: ["Verifies JWT signature", "Checks expiration timestamp"],
			IdentifierTokens: ["validate", "access", "token"]);

		var synopsis = CatalogSynopsisGenerator.GenerateDeterministicSynopsis(unit);

		await Assert.That(synopsis).IsEqualTo(
			"TokenService.ValidateAccessToken (csharp:method). Verifies JWT signature Checks expiration timestamp Signature: public bool ValidateAccessToken(string token). Identifiers: validate access token");
	}

	[Test]
	public async Task GenerateDeterministicSynopsis_TruncatesAt300RunesSafely()
	{
		var longComment = new string('é', 350);
		var unit = new CatalogUnit(
			NodeId: "fn:long",
			Name: "ProcessPayload",
			Kind: "typescript:function",
			Owner: string.Empty,
			Signature: "export function ProcessPayload()",
			DeclarationSource: string.Empty,
			Comments: [longComment],
			IdentifierTokens: ["process", "payload"]);

		var synopsis = CatalogSynopsisGenerator.GenerateDeterministicSynopsis(unit);

		await Assert.That(synopsis.EnumerateRunes().Count()).IsEqualTo(CatalogSynopsisGenerator.MaxDeterministicSynopsisLength);
	}

	[Test]
	public async Task ComputeInputFingerprint_IsDeterministicAndRespectsSourceLimit()
	{
		var unitA = new CatalogUnit(
			NodeId: "fn:1",
			Name: "RotateKey",
			Kind: "go:function",
			Owner: string.Empty,
			Signature: "func RotateKey(ctx context.Context) error",
			DeclarationSource: "func RotateKey(ctx context.Context) error { return rotateV1(ctx) }",
			Comments: ["Rotates signing key"],
			IdentifierTokens: ["rotate", "key"]);

		var unitB = unitA with
		{
			DeclarationSource = "func RotateKey(ctx context.Context) error { return rotateV2(ctx) }",
		};

		// With sourceLimit = 0, DeclarationSource is omitted so both produce the same fingerprint.
		var fpA0 = CatalogSynopsisGenerator.ComputeInputFingerprint(unitA, sourceLimit: 0);
		var fpB0 = CatalogSynopsisGenerator.ComputeInputFingerprint(unitB, sourceLimit: 0);
		await Assert.That(fpA0).IsEqualTo(fpB0);
		await Assert.That(fpA0.Length).IsEqualTo(64);

		// With sourceLimit > 0 covering the body difference, fingerprints diverge.
		var fpA1024 = CatalogSynopsisGenerator.ComputeInputFingerprint(unitA, sourceLimit: 1024);
		var fpB1024 = CatalogSynopsisGenerator.ComputeInputFingerprint(unitB, sourceLimit: 1024);
		await Assert.That(fpA1024).IsNotEqualTo(fpB1024);

		// Repeated calls produce identical hex SHA-256.
		await Assert.That(CatalogSynopsisGenerator.ComputeInputFingerprint(unitA, sourceLimit: 1024)).IsEqualTo(fpA1024);
	}

	[Test]
	public async Task ExtractCatalogUnits_ExtractsCommentsSignaturesOwnersAndRespectsOmitFlag()
	{
		const string code = """
			// Validates bearer credentials
			// and enforces audience checks.
			export function validateBearerToken(raw: string): boolean {
				return raw.startsWith("Bearer ");
			}
			""";
		var bytes = Encoding.UTF8.GetBytes(code);
		var span = new Span("src/auth.ts", 3, 1, 5, 2);
		var evidence = new FactEvidence(span, "hash-auth", "typescript", "tree-sitter", Confidence.Extracted);
		var fnNode = new Node("fn:validate", "typescript:function", "validateBearerToken", "src/auth.ts::validateBearerToken", evidence);
		var fileNode = new Node("file:auth", "file", "src/auth.ts", "src/auth.ts", evidence);
		var facts = new Facts([fileNode, fnNode], []);

		var units = CatalogSynopsisGenerator.ExtractCatalogUnits(
			new SourceInput("project:.", "src/auth.ts", bytes),
			facts);

		await Assert.That(units.Count).IsEqualTo(1);
		await Assert.That(units[0].Name).IsEqualTo("validateBearerToken");
		await Assert.That(units[0].Signature).IsEqualTo("export function validateBearerToken(raw: string): boolean");
		await Assert.That(units[0].Comments.Count).IsEqualTo(2);
		await Assert.That(units[0].Comments[0]).IsEqualTo("Validates bearer credentials");
		await Assert.That(units[0].IdentifierTokens).Contains("validate");
		await Assert.That(units[0].IdentifierTokens).Contains("bearer");
		await Assert.That(units[0].IdentifierTokens).Contains("token");

		var omitted = CatalogSynopsisGenerator.ExtractCatalogUnits(
			new SourceInput("project:.", "src/auth.ts", bytes, OmitCatalogUnits: true),
			facts);
		await Assert.That(omitted.Count).IsEqualTo(0);
	}
}
