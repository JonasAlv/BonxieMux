namespace Skua.Core.Utils;

public class DefaultProvider
{
    public static object? GetDefault<T>(Type type)
    {
        if (type == null)
            return default(T);

        if (type.IsArray)
            return Array.CreateInstance(type.GetElementType()!, 0);

        if (type == typeof(string))
            return string.Empty;

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            return Array.CreateInstance(type.GetGenericArguments()[0], 0);

        return default(T);
    }
}
