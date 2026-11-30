namespace Platform.Admin;

/// <summary>
/// Marker for <c>Resources/SharedResource.{th,en}.resx</c>. Keys are prefixed by feature
/// (e.g. <c>Tenants.Title</c>, <c>Config.Search</c>, <c>Common.Save</c>).
/// </summary>
#pragma warning disable CA1052 // Static holder types should be static or not inheritable: IStringLocalizer<T> needs an instantiable type argument.
public sealed class SharedResource
#pragma warning restore CA1052
{
}
