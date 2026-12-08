using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;

namespace ApiClientBuilderExtensions;

// The names of clients that AddApiClient configured, kept in the service collection.
internal sealed class ApiClientNames
{
	private readonly HashSet<string> _names = new(StringComparer.Ordinal);

	public int Count
	{
		get { lock (_names) return _names.Count; }
	}

	public bool Add(string name)
	{
		lock (_names) return _names.Add(name);
	}

	public static ApiClientNames? Find(IServiceCollection services) =>
		services.Select(d => d.ImplementationInstance).OfType<ApiClientNames>().FirstOrDefault();
}

// The shared Resilience values from AddApiClientDefaults, flattened to relative keys.
internal sealed class ApiClientDefaults(IReadOnlyDictionary<string, string?> values)
{
	public IReadOnlyDictionary<string, string?> Values { get; } = values;

	public static ApiClientDefaults? Find(IServiceCollection services) =>
		services.Select(d => d.ImplementationInstance).OfType<ApiClientDefaults>().FirstOrDefault();
}
