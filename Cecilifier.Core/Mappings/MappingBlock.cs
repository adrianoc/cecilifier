namespace Cecilifier.Core.Mappings
{
    public class MappingBlock
    {
        public LineInformation Begin { get; } = new();
        public LineInformation End { get; } = new();

        public override string ToString()
        {
            return $"{{{Begin}, {End}}}";
        }
    }
}
