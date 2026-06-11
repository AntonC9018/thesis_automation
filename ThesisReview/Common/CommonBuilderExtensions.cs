using System.Diagnostics.Contracts;
using WordPdfConversion;

public static class CommonBuilderExtensions
{
    extension(IValidate builder)
    {
        public void ValidateAndThrow()
        {
            var x = builder.GetValidation();
            x.ThrowIfInvalid();
        }

        [Pure]
        public ValidationHelper GetValidation()
        {
            var h = new ValidationHelper();
            builder.Validate(ref h);
            return h;
        }

        public bool Validate(ErrorSink sink, ValidatedObjectData objectData)
        {
            var validationResult = builder.GetValidation();
            bool result = true;
            if (validationResult.GetMissingFields() is { } missingFields)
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
            if (validationResult.GetFieldErrors() is { } fieldErrors)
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
    string Tag);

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

