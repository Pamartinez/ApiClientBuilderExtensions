using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace ApiClientBuilderExtensions.Tests;

internal sealed class FakeHttpMessageHandler : HttpMessageHandler
{
	private readonly Func<int, CancellationToken, Task<HttpResponseMessage>> _callback;
	private int _calls;

	public FakeHttpMessageHandler(Func<int, CancellationToken, Task<HttpResponseMessage>> callback) => _callback = callback;

	public int Calls => _calls;

	protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
		_callback(Interlocked.Increment(ref _calls), cancellationToken);
}
