namespace Zendiator;

public interface IValidationErrors
{
    IReadOnlyDictionary<string, string[]> Errors
    {
        get;
    }
}
