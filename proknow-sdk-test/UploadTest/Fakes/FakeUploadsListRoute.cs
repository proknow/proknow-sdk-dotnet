using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;

namespace ProKnow.Upload.Test
{
    /// <summary>
    /// Provides a fake workspace uploads listing. Register <see cref="Handle"/> with <see cref="ProKnow.Test.FakeProKnowApi"/>
    /// for the route "/workspaces/{id}/uploads/".
    /// </summary>
    /// <remarks>
    /// Visible records are paged in (updated_at, id) order. "updated" alone is inclusive; with "after", the query starts
    /// after the specified (updated_at, id) pair. Tests can change or hide records between requests.
    /// </remarks>
    public class FakeUploadsListRoute
    {
        private readonly List<FakeUpload> _uploads = new List<FakeUpload>();

        /// <summary>
        /// The maximum number of records returned per request
        /// </summary>
        public int PageSize { get; set; } = 200;

        /// <summary>
        /// The callback invoked before each listing response, with the 1-based request number
        /// </summary>
        public Action<int> OnRequest { get; set; }

        /// <summary>
        /// The listing queries received, in order
        /// </summary>
        public List<Query> Queries { get; } = new List<Query>();

        /// <summary>
        /// Adds an upload record
        /// </summary>
        /// <param name="id">The upload ID</param>
        /// <param name="status">The processing status</param>
        /// <param name="updatedAt">The update timestamp</param>
        /// <param name="visible">Whether the record appears in listings</param>
        public void Add(string id, string status, long updatedAt, bool visible = true)
        {
            _uploads.Add(new FakeUpload { Id = id, Status = status, UpdatedAt = updatedAt, Visible = visible });
        }

        /// <summary>
        /// Changes the status and timestamp of an upload record
        /// </summary>
        /// <param name="id">The upload ID</param>
        /// <param name="status">The processing status</param>
        /// <param name="updatedAt">The update timestamp</param>
        public void Set(string id, string status, long updatedAt)
        {
            var upload = _uploads.Single(t => t.Id == id);
            upload.Status = status;
            upload.UpdatedAt = updatedAt;
        }

        /// <summary>
        /// Changes whether an upload record appears in listings
        /// </summary>
        /// <param name="id">The upload ID</param>
        /// <param name="visible">Whether the record appears in listings</param>
        public void SetVisible(string id, bool visible)
        {
            _uploads.Single(t => t.Id == id).Visible = visible;
        }

        /// <summary>
        /// Answers a listing request
        /// </summary>
        /// <param name="queryParameters">The query parameters of the request</param>
        /// <returns>The page of matching records</returns>
        public object Handle(NameValueCollection queryParameters)
        {
            OnRequest?.Invoke(Queries.Count + 1);

            long? updated = queryParameters["updated"] != null ? long.Parse(queryParameters["updated"]) : (long?)null;
            string after = queryParameters["after"];

            var matches = _uploads.Where(t => t.Visible);
            if (updated != null && after == null)
            {
                matches = matches.Where(t => t.UpdatedAt >= updated);
            }
            else if (updated != null)
            {
                matches = matches.Where(t => t.UpdatedAt > updated || (t.UpdatedAt == updated && string.CompareOrdinal(t.Id, after) > 0));
            }
            var page = matches
                .OrderBy(t => t.UpdatedAt)
                .ThenBy(t => t.Id, StringComparer.Ordinal)
                .Take(PageSize)
                .Select(t => new { id = t.Id, name = $"{t.Id}.dcm", size = 1L, status = t.Status, updated_at = t.UpdatedAt })
                .ToList();

            Queries.Add(new Query { Updated = updated, After = after, Returned = page.Count });
            return page;
        }

        private class FakeUpload
        {
            public string Id { get; set; }
            public string Status { get; set; }
            public long UpdatedAt { get; set; }
            public bool Visible { get; set; }
        }

        /// <summary>
        /// A listing query received
        /// </summary>
        public class Query
        {
            /// <summary>The "updated" query parameter, if any</summary>
            public long? Updated { get; set; }

            /// <summary>The "after" query parameter, if any</summary>
            public string After { get; set; }

            /// <summary>The number of records returned</summary>
            public int Returned { get; set; }
        }
    }
}
