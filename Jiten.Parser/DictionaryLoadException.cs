namespace Jiten.Parser;

public sealed class DictionaryLoadException(string message, Exception innerException) : Exception(message, innerException);
