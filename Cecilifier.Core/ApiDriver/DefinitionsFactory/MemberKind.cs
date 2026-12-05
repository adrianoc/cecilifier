#nullable enable
namespace Cecilifier.Core.ApiDriver;

public enum MemberKind
{
    None = 0,
    Class,
    Struct,
    Enum,
    Interface,
    Delegate,
    Field,
    Property,
    Event,
    Method,
    Constructor,
    Destructor,
}
