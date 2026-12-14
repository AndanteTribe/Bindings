using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Bindings;

internal static class OperationExtensions
{
    /// <summary>
    /// Returns the field or property accessed directly through an instance-reference operation.
    /// Static accesses and accesses through locals, parameters, or other expressions do not match.
    /// </summary>
    public static ISymbol? GetReferencedInstanceMember(this IOperation? operation) => operation switch
    {
        IFieldReferenceOperation { Instance: IInstanceReferenceOperation } field => field.Field,
        IPropertyReferenceOperation { Instance: IInstanceReferenceOperation } property => property.Property,
        _ => null,
    };
}