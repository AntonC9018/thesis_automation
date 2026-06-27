using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ScheduleLib.Helper;

namespace DocumentDatabase;

public partial interface IDocumentEvents
{
}

public sealed class DocumentDb(
    IDocumentEvents _events) 
    : IDocumentDb
{
    public DocumentDb Source => this;
    internal IDocumentEvents Events => _events;
}

