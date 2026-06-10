using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DocumentDatabase;
using Word = Microsoft.Office.Interop.Word;

namespace WordPdfConversion;

public readonly record struct ConditionalFactoryErrorSink(
    ErrorSink Sink);

public interface IConditionalFactory<T>
{
    public bool CanCreate { get; }
    public ValueTask<T?> Create(
            ConditionalFactoryErrorSink sink,
            CancellationToken cancellationToken);
}

[SupportedOSPlatform("windows")]
public sealed class WordDocxPdfConverter : IDocxPdfConverter
{
    private readonly StaWordApplicationHost _wordHost;
    private WordDocxPdfConverter(StaWordApplicationHost wordHost)
    {
        _wordHost = wordHost;
    }

    public static WordDocxPdfConverterFactory Factory => new();

    public readonly struct WordDocxPdfConverterFactory 
        : IConditionalFactory<IDocxPdfConverter>
    {
        public bool CanCreate => OperatingSystem.IsWindows();

        public async ValueTask<IDocxPdfConverter?> Create(
            ConditionalFactoryErrorSink sink,
            CancellationToken cancellationToken)
        {
            var wordHost = await StaWordApplicationHost.TryCreate(cancellationToken);
            if (wordHost is null)
            {
                Debug.Fail("This should not happen");
                return null;
            }
            return new WordDocxPdfConverter(wordHost);
        }
    }

    public ValueTask ToPdf(
        DocumentBatch batch,
        DocxPdfConversionErrorSink errorSink,
        CancellationToken cancellationToken)
    {
        if (batch.Documents.IsEmpty)
        {
            return ValueTask.CompletedTask;
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var b = new PdfBatch(
            WorkItems: batch.Documents,
            Database: batch.Database,
            Completion: completion,
            ErrorSink: errorSink,
            CancellationToken: cancellationToken);
        _wordHost.AddBatch(b);
        return new(completion.Task);
    }

    private static void ExportPdf(
        Word.Application word,
        DocumentConversionData data,
        DocumentDb db,
        DocxPdfConversionErrorSink errorSink)
    {
        Word.Document? document = null;
        try
        {
            var inputDocument = db.Get(data.InputDocumentId);
            var outputDocument = db.Get(data.OutputDocumentId);

            var inputSink = errorSink.ForDocument(inputDocument.Id);
            try
            {
                // TODO: check if can open multiple documents.
                document = word.Documents.Open(
                    FileName: inputDocument.FullPath,
                    ConfirmConversions: false,
                    ReadOnly: true,
                    AddToRecentFiles: false,
                    Visible: false);
            }
            catch (Exception e)
            {
                inputSink.OpenError(e);
                return;
            }

            try
            {
                document.Repaginate();
            }
            catch (Exception e)
            {
                inputSink.RepaginateError(e);
                return;
            }

            try
            {
                document.ExportAsFixedFormat(
                    OutputFileName: outputDocument.FullPath,
                    ExportFormat: Word.WdExportFormat.wdExportFormatPDF,
                    OpenAfterExport: false);
            }
            catch (Exception e)
            {
                errorSink.ForDocument(outputDocument.Id).OutputError(e);
                return;
            }
        }
        finally
        {
            if (document is not null)
            {
                document.Close(Word.WdSaveOptions.wdDoNotSaveChanges);
                Marshal.FinalReleaseComObject(document);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _wordHost.DisposeAsync();
    }

    private sealed class StaWordApplicationHost : IAsyncDisposable
    {
        private readonly BlockingCollection<PdfBatch> _batches = [];
        private readonly Thread _thread;
        private readonly TaskCompletionSource _startCompletion;

        private StaWordApplicationHost(TaskCompletionSource doneInitializing)
        {
            _startCompletion = doneInitializing;
            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "Word DOCX conversion STA",
            };
            _thread.SetApartmentState(ApartmentState.STA);
        }

        public static async ValueTask<StaWordApplicationHost?> TryCreate(
            CancellationToken cancellationToken)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = new StaWordApplicationHost(tcs);
            host._thread.Start();
            try
            {
                var task = tcs.Task;
                await task.WaitAsync(cancellationToken);
                return host;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            // TODO: For now let's allow it to throw, but I think it should just be recorded.
        }

        public void AddBatch(PdfBatch batch)
        {
            _batches.Add(batch);
        }

        private void Run()
        {
            Word.Application? word = null;
            try
            {
                word = new Word.Application
                {
                    Visible = false,
                    DisplayAlerts = Word.WdAlertLevel.wdAlertsNone,
                };
                _startCompletion.SetResult();

                foreach (var batch in _batches.GetConsumingEnumerable())
                {
                    ProcessBatch();
                    continue;

                    void ProcessBatch()
                    {
                        foreach (var item in batch.WorkItems)
                        {
                            ExportPdf(word, item, batch.Database, batch.ErrorSink);
                            if (batch.CancellationToken.IsCancellationRequested)
                            {
                                batch.Completion.SetCanceled();
                                return;
                            }
                        }
                        batch.Completion.SetResult();
                    }
                }
            }
            catch (Exception e)
            {
                if (e is OperationCanceledException)
                {
                    _startCompletion.TrySetCanceled();
                }
                else
                {
                    _startCompletion.TrySetException(e);
                }
            }
            finally
            {
                if (word is not null)
                {
                    try
                    {
                        word.Quit(Word.WdSaveOptions.wdDoNotSaveChanges);
                    }
                    catch
                    {
                    }
                    finally
                    {
                        Marshal.FinalReleaseComObject(word);
                    }
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _batches.CompleteAdding();
            await Task.Run(_thread.Join);
            _batches.Dispose();
        }

        private readonly record struct StartResult(bool Success);
    }

    private readonly record struct PdfBatch(
        ImmutableArray<DocumentConversionData> WorkItems,
        DocumentDb Database,
        DocxPdfConversionErrorSink ErrorSink, 
        TaskCompletionSource Completion,
        CancellationToken CancellationToken);
}

internal static class DocxPdfConversionErrorSinkExtensions
{
    extension (DocxPdfConversionErrorSink self)
    {
        internal DocumentSink ForDocument(DocumentId id)
        {
            return new(self, id);
        }
    }
}

internal readonly struct DocumentSink(
    DocxPdfConversionErrorSink Sink,
    DocumentId Id)
{
    private void Add(Exception exception, ErrorReason reason)
    {
        var x = new DocxPdfConversionError(
            Id,
            RecordedException: exception,
            Reason: reason);
        Sink.AddError(x);
    }
    public void OpenError(Exception exception)
    {
        Add(exception, ErrorReason.InputError);
    }
    public void RepaginateError(Exception exception)
    {
        Add(exception, ErrorReason.CouldNotDeterminePageCount);
    }
    public void OutputError(Exception exception)
    {
        Add(exception, ErrorReason.OutputError);
    }
}

