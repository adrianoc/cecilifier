namespace Cecilifier.ApiDriver.SystemReflectionMetadata.DelayedDefinitions;

internal record MethodDefinitionRecord(Func<SystemReflectionMetadataContext, MethodDefinitionRecord, string> DefinitionFunction, string MethodVariable, int Index)
{
    public string FirstParameterHandle => "MetadataTokens.ParameterHandle(metadata.GetRowCount(TableIndex.Param) + 1)";
    public string LocalSignatureHandleVariable { get; set; } = "default(StandaloneSignatureHandle)";
    
    public IList<LocalVariableRecord> LocalVariables { get; init; } = new List<LocalVariableRecord>();
}
