using System.Diagnostics.Contracts;
using Common;
using WordPdfConversion;

namespace ThesisReview.Common;

public static class CommonBuilderExtensions
{
    extension (ValidationHelper h) 
    {
        public bool WriteToSink(ErrorSink sink, ValidatedObjectData objectData)
        {
            bool result = true;
            if (h.GetMissingFields() is { } missingFields)
            {
                result = false;
                foreach (var field in missingFields)
                {
                    var e = new MissingFieldValidationError(
                        ObjectData: objectData,
                        FieldName: field);
                    sink.Add(e);
                }
            }
            if (h.GetFieldErrors() is { } fieldErrors)
            {
                result = false;
                foreach (var (field, err) in fieldErrors)
                {
                    var e = new FieldValidationError(
                        ObjectData: objectData,
                        FieldName: field,
                        Error: err);
                    sink.Add(e);
                }
            }
            return result;
        }
    }
}

// Idk what this could be used for yet.
public readonly record struct ValidatedObjectData(
    object ObjectTag,
    string CategoryTag);

public readonly record struct MissingFieldValidationError(
    ValidatedObjectData ObjectData,
    string FieldName);

public readonly record struct FieldValidationError(
    ValidatedObjectData ObjectData,
    string FieldName,
    string Error);

public interface IValidate
{
    public void Validate(ref ValidationHelper h);
}

