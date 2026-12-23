using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Web;

namespace ProKnow.Test
{
    /// <summary>
    /// Provides a fake ProKnow API for tests using <see cref="Requestor"/>. Tests register routes with <see cref="Map"/> or
    /// <see cref="MapGet"/>; requests to unregistered routes return 404 Not Found.
    /// </summary>
    public class FakeProKnowApi : HttpMessageHandler
    {
        private const string ApiPrefix = "/api";
        private readonly Dictionary<(HttpMethod Method, string Route), Func<HttpRequestMessage, HttpResponseMessage>> _routes =
            new Dictionary<(HttpMethod, string), Func<HttpRequestMessage, HttpResponseMessage>>();

        /// <summary>
        /// The requests received, in order, including requests to unregistered routes
        /// </summary>
        public List<RecordedRequest> Requests { get; } = new List<RecordedRequest>();

        /// <summary>
        /// Registers a handler for requests with the specified method and route
        /// </summary>
        /// <param name="method">The HTTP method</param>
        /// <param name="route">The API route without the "/api" prefix</param>
        /// <param name="handler">The handler for HTTP requests</param>
        public void Map(HttpMethod method, string route, Func<HttpRequestMessage, HttpResponseMessage> handler)
        {
            _routes[(method, route)] = handler;
        }

        /// <summary>
        /// Registers a handler for GET requests. The handler's result is serialized as the JSON body of a 200 OK response.
        /// </summary>
        /// <param name="route">The API route without the "/api" prefix</param>
        /// <param name="handler">The handler that creates a response body from query parameters</param>
        public void MapGet(string route, Func<NameValueCollection, object> handler)
        {
            Map(HttpMethod.Get, route, request =>
            {
                var body = handler(HttpUtility.ParseQueryString(request.RequestUri.Query));
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
                };
            });
        }

        /// <inheritdoc/>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri.AbsolutePath;
            var route = path.StartsWith(ApiPrefix) ? path.Substring(ApiPrefix.Length) : path;
            Requests.Add(new RecordedRequest { Method = request.Method, Route = route, Query = HttpUtility.ParseQueryString(request.RequestUri.Query) });

            if (_routes.TryGetValue((request.Method, route), out var handler))
            {
                return Task.FromResult(handler(request));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent($"The fake ProKnow API has no route for {request.Method} {route}")
            });
        }

        /// <summary>
        /// A request received by the fake API
        /// </summary>
        public class RecordedRequest
        {
            /// <summary>The HTTP method</summary>
            public HttpMethod Method { get; set; }

            /// <summary>The API route without the "/api" prefix</summary>
            public string Route { get; set; }

            /// <summary>The query parameters</summary>
            public NameValueCollection Query { get; set; }
        }
    }
}
