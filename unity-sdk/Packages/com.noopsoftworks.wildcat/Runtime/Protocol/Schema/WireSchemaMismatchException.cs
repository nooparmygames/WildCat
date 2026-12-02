namespace WildCat.Protocol
{
    /// <summary>The frame identifies a schema format that this connection cannot read.</summary>
    public sealed class WireSchemaMismatchException : WireFormatException
    {
        public WireSchemaMismatchException() : base("Incompatible WildCat schema version.")
        {
        }
    }
}
