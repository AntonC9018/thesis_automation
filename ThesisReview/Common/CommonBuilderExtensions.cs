using System.Diagnostics.Contracts;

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
    }
}

public interface IValidate
{
    public void Validate(ref ValidationHelper h);
}

