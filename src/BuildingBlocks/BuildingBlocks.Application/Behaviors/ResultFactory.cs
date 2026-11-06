using System.Reflection;
using BuildingBlocks.Domain;

namespace BuildingBlocks.Application.Behaviors;

/// <summary>Creates a failed Result or Result&lt;T&gt; when T is only known at runtime. The factory is built once per type.</summary>
internal static class ResultFactory<TResult>
    where TResult : Result
{
    private static readonly Func<Error, TResult> CreateFailure = BuildFailureFactory();

    public static TResult Failure(Error error) => CreateFailure(error);

    private static Func<Error, TResult> BuildFailureFactory()
    {
        if (typeof(TResult) == typeof(Result))
        {
            return error => (TResult)Result.Failure(error);
        }

        var valueType = typeof(TResult).GetGenericArguments()[0];
        var method = typeof(Result)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == nameof(Result.Failure) && m.IsGenericMethodDefinition)
            .MakeGenericMethod(valueType);

        return method.CreateDelegate<Func<Error, TResult>>();
    }
}
