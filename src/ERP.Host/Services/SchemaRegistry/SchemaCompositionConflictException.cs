using ERP.SchemaRegistry;

namespace ERP.Host.Services.SchemaRegistry;

/// <summary>
/// Thrown when the composition of a requested effective schema contains
/// refused merges (a relaxation, retype, removal, or unresolvable keyword
/// collision that arrived without a justified override); the HTTP surface
/// maps this to 409 with the conflict list in the body.
/// </summary>
public sealed class SchemaCompositionConflictException : Exception
{
    /// <summary>Creates the exception from a composition conflict list.</summary>
    public SchemaCompositionConflictException(IReadOnlyList<CompositionConflict> conflicts)
        : base("The composed schema has refused merges; resolve them with justified overrides or fix the overlay.")
    {
        Conflicts = conflicts ?? Array.Empty<CompositionConflict>();
    }

    /// <summary>Every refused merge, in composition order.</summary>
    public IReadOnlyList<CompositionConflict> Conflicts { get; }
}
