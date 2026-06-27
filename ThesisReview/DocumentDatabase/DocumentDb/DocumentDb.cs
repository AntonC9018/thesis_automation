namespace DocumentDatabase;

public partial interface IDocumentEvents
{
}

public sealed partial class DocumentDb(
    IDocumentEvents _events) 
    : IDocumentDb
{
    public DocumentDb Source => this;
    internal IDocumentEvents Events => _events;
}

