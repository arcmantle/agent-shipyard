using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;

namespace AgentLogbook.Mcp;

/// <summary>
/// A tool string parameter that must not be empty. It is <see cref="MinLengthAttribute"/> with a length of 1, so the schema of the tool gets <c>minLength</c> 1.
/// The base attribute warns about reflection on collection types. No tool parameter that has this attribute is a collection.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property)]
internal sealed class NonEmptyAttribute : MinLengthAttribute
{
	[UnconditionalSuppressMessage("Trimming", "IL2026:RequiresUnreferencedCode", Justification = "Only string parameters use this attribute.")]
	public NonEmptyAttribute()
		: base(1)
	{
	}
}
