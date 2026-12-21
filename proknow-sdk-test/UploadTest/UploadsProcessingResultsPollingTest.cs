using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProKnow.Test;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace ProKnow.Upload.Test
{
    /// <summary>
    /// Tests the polling in <see cref="Uploads.GetUploadProcessingResultsAsync(WorkspaceItem, IList{UploadResult})"/>
    /// against a <see cref="FakeUploadsListRoute"/> on a <see cref="FakeProKnowApi"/>, so that the order in which uploads
    /// become visible can be controlled.  These tests do not use a ProKnow environment.
    /// </summary>
    [TestClass]
    public class UploadsProcessingResultsPollingTest
    {
        private const string WorkspaceId = "workspace1";
        private readonly WorkspaceItem _workspaceItem = new WorkspaceItem { Id = WorkspaceId };
        private FakeProKnowApi _fakeApi;
        private FakeUploadsListRoute _fakeUploads;
        private ProKnowApi _proKnow;
        private HttpClient _initialClient;
        private HttpClient _client;

        [TestInitialize]
        public void TestInitialize()
        {
            // Direct the SDK's requests to the fake, which lists the uploads in the workspace
            _fakeUploads = new FakeUploadsListRoute();
            _fakeApi = new FakeProKnowApi();
            _fakeApi.MapGet($"/workspaces/{WorkspaceId}/uploads/", _fakeUploads.Handle);
            _initialClient = Requestor.HttpClient;
            _client = new HttpClient(_fakeApi);
            Requestor.HttpClient = _client;

            // Between polling rounds that leave uploads unresolved, the SDK waits for the next RetryDelays value (by default
            // 200 ms five times, then 1000 ms 29 times) and gives up once they are used up.  The position in the list
            // (retryDelayIndex) goes back to the start whenever an upload resolves.  The tests use 1 ms delays so that they
            // run quickly.  Five delays allow five rounds in a row without an upload resolving, which is enough for most
            // tests; a test that needs more rounds, or fewer in order to reach the timeout, sets its own.
            _proKnow = new ProKnowApi("http://fake.proknow.test", "id", "secret");
            _proKnow.Uploads.RetryDelays = Enumerable.Repeat(1, 5).ToList();
        }

        [TestCleanup]
        public void TestCleanup()
        {
            Requestor.HttpClient = _initialClient;
            _client.Dispose();
        }

        [TestMethod]
        public async Task GetUploadProcessingResultsAsyncTest_RoundStartAdvancesAsOldestUnresolvedResolves()
        {
            // The caller is waiting for both A and B.  Each round after the first starts at the earliest last observed update
            // among the uploads still unresolved, so the round start moves forward once A resolves.

            // Listing requests by polling round:
            //   Round 1 (requests 1-2): from the beginning; returns A and B
            //   Round 2 (requests 3-4): round start is A's last observed update; A completes before request 3
            //   Round 3 (request 5):    round start is B's last observed update, since A is resolved; B completes before
            //                           request 5
            _fakeUploads.Add("a", "processing", 100);
            _fakeUploads.Add("b", "processing", 200);
            _fakeUploads.OnRequest = n =>
            {
                if (n == 3)
                {
                    _fakeUploads.Set("a", "completed", 150);
                }
                if (n == 5)
                {
                    _fakeUploads.Set("b", "completed", 250);
                }
            };

            var results = await _proKnow.Uploads.GetUploadProcessingResultsAsync(_workspaceItem, UploadResults("a", "b"));

            Assert.AreEqual(2, results.Results.Count);
            CollectionAssert.AreEquivalent(new[] { "a", "b" }, results.Results.Select(t => t.Id).ToArray());
            Assert.IsTrue(results.Results.All(t => t.Status == "completed"));
            Assert.IsFalse(results.WereRetryDelaysExhausted);

            // Each round starts where described above, and there are no further requests
            Assert.IsNull(_fakeUploads.Queries[0].Updated);
            Assert.AreEqual(100, _fakeUploads.Queries[2].Updated);
            Assert.IsNull(_fakeUploads.Queries[2].After);
            Assert.AreEqual(200, _fakeUploads.Queries[4].Updated);
            Assert.IsNull(_fakeUploads.Queries[4].After);
            Assert.AreEqual(5, _fakeUploads.Queries.Count);
        }

        [TestMethod]
        public async Task GetUploadProcessingResultsAsyncTest_RoundStartAdvancesWhenProcessingUploadIsUpdated()
        {
            // A remains unresolved when its updated_at advances.  Once the newer timestamp is observed, the next round
            // should start there rather than continuing to rescan from its first observed timestamp.

            // Listing requests by polling round:
            //   Round 1 (requests 1-2): from the beginning; A is processing at 100, followed by an empty page
            //   Round 2 (requests 3-4): starts at 100; A is still processing but is updated to 150 before request 3,
            //                           followed by an empty page
            //   Round 3 (request 5):    starts at 150; A completes at 160 before request 5
            _fakeUploads.Add("a", "processing", 100);
            _fakeUploads.OnRequest = n =>
            {
                if (n == 3)
                {
                    _fakeUploads.Set("a", "processing", 150);
                }
                if (n == 5)
                {
                    _fakeUploads.Set("a", "completed", 160);
                }
            };

            var results = await _proKnow.Uploads.GetUploadProcessingResultsAsync(_workspaceItem, UploadResults("a"));

            Assert.AreEqual("completed", results.Results.Single(t => t.Id == "a").Status);
            Assert.AreEqual(5, _fakeUploads.Queries.Count);

            // Each later round starts at A's most recently observed update, inclusive and without an "after"
            Assert.AreEqual(100, _fakeUploads.Queries[2].Updated);
            Assert.IsNull(_fakeUploads.Queries[2].After);
            Assert.AreEqual(150, _fakeUploads.Queries[4].Updated);
            Assert.IsNull(_fakeUploads.Queries[4].After);
        }

        [TestMethod]
        public async Task GetUploadProcessingResultsAsyncTest_CompletionHeldBehindCursor()
        {
            // A's completion becomes visible with an updated_at earlier than the page cursor, which has advanced to B, an
            // unrequested upload.  The next round must restart at A's last observed update to find the completion.

            // Listing requests by polling round:
            //   Round 1 (requests 1-2): from the beginning; returns A and B, then A's completion becomes visible before
            //                           request 2, behind the cursor that B moved forward, so it is not returned
            //   Round 2 (request 3):    round start is A's last observed update; returns A's completion
            _fakeUploads.Add("a", "processing", 100);
            _fakeUploads.Add("b", "processing", 900);
            _fakeUploads.OnRequest = n =>
            {
                if (n == 2)
                {
                    _fakeUploads.Set("a", "completed", 192);
                }
            };

            var results = await _proKnow.Uploads.GetUploadProcessingResultsAsync(_workspaceItem, UploadResults("a"));

            Assert.AreEqual("completed", results.Results.Single(t => t.Id == "a").Status);

            // Round 1's last request is past A's completion and cannot see it; round 2 must restart at A's last observed
            // update and find the completion.
            Assert.AreEqual(3, _fakeUploads.Queries.Count);
            Assert.AreEqual(900, _fakeUploads.Queries[1].Updated);
            Assert.AreEqual("b", _fakeUploads.Queries[1].After);
            Assert.AreEqual(0, _fakeUploads.Queries[1].Returned);
            Assert.AreEqual(100, _fakeUploads.Queries[2].Updated);
            Assert.IsNull(_fakeUploads.Queries[2].After);
            Assert.AreEqual(2, _fakeUploads.Queries[2].Returned);
        }

        [DataTestMethod]
        [DataRow("completed")]
        [DataRow("pending")]
        [DataRow("failed")]
        public async Task GetUploadProcessingResultsAsyncTest_AlreadyTerminalOnFirstListing(string status)
        {
            // A is already in a terminal status when first listed, so it is returned without another polling round.

            // Listing requests by polling round:
            //   Round 1 (request 1): from the beginning; returns A in the terminal status selected by the data row
            _fakeUploads.Add("a", status, 100);

            var results = await _proKnow.Uploads.GetUploadProcessingResultsAsync(_workspaceItem, UploadResults("a"));

            Assert.AreEqual(1, results.Results.Count);
            Assert.AreEqual("a", results.Results[0].Id);
            Assert.AreEqual(status, results.Results[0].Status);
            Assert.IsFalse(results.WereRetryDelaysExhausted);
            Assert.AreEqual(1, _fakeUploads.Queries.Count);
        }

        [TestMethod]
        public async Task GetUploadProcessingResultsAsyncTest_DuplicateUploadIds()
        {
            // Two requested uploads share an upload ID (e.g., duplicate content) and are both resolved by the one record.

            // Listing requests by polling round:
            //   Round 1 (requests 1-2): from the beginning; A is processing
            //   Round 2 (request 3):    round start is A's last observed update; A completes before request 3
            _fakeUploads.Add("a", "processing", 100);
            _fakeUploads.OnRequest = n =>
            {
                if (n == 3)
                {
                    _fakeUploads.Set("a", "completed", 150);
                }
            };

            var results = await _proKnow.Uploads.GetUploadProcessingResultsAsync(_workspaceItem, UploadResults("a", "a"));

            Assert.AreEqual(1, results.Results.Count);
            Assert.AreEqual("a", results.Results[0].Id);
            Assert.AreEqual("completed", results.Results[0].Status);
            Assert.IsFalse(results.WereRetryDelaysExhausted);
        }

        [TestMethod]
        public async Task GetUploadProcessingResultsAsyncTest_LongHistoryIsNotRescanned()
        {
            // The workspace has many other uploads that were updated before A, some of them still processing, so listing them
            // takes several pages (3 records per page here).  The caller is not waiting for them, so their status does not
            // matter.  Only the first round pages through them; a later round's round start is A's last observed update, so
            // it only receives records updated at or after that.

            // Listing requests by polling round:
            //   Round 1 (requests 1-5): from the beginning; pages of 3, 3, 3 and 2 records, then an empty page
            //   Round 2 (request 6):    round start is A's last observed update; A completes before request 6
            _fakeUploads.PageSize = 3;
            for (var i = 1; i <= 10; i++)
            {
                _fakeUploads.Add($"h{i:D2}", i % 2 == 0 ? "processing" : "completed", i);
            }
            _fakeUploads.Add("a", "processing", 1000);
            _fakeUploads.OnRequest = n =>
            {
                if (n == 6)
                {
                    _fakeUploads.Set("a", "completed", 1001);
                }
            };

            var results = await _proKnow.Uploads.GetUploadProcessingResultsAsync(_workspaceItem, UploadResults("a"));

            // Only A is reported; the other uploads, including those still processing, are not tracked
            Assert.AreEqual(1, results.Results.Count);
            Assert.AreEqual("completed", results.Results.Single(t => t.Id == "a").Status);

            // Round 1 pages through the 11 records (3 + 3 + 3 + 2), then an empty page.  The polling ends with round 2, as
            // soon as A completes, so the other uploads that are still processing did not hold up the result.
            Assert.AreEqual(6, _fakeUploads.Queries.Count);
            CollectionAssert.AreEqual(new[] { 3, 3, 3, 2, 0 }, _fakeUploads.Queries.Take(5).Select(t => t.Returned).ToArray());

            // Round 2 is a single request whose round start is A's last observed update, which is after all of the other
            // uploads
            Assert.AreEqual(1000, _fakeUploads.Queries[5].Updated);
            Assert.IsNull(_fakeUploads.Queries[5].After);
        }

        [TestMethod]
        public async Task GetUploadProcessingResultsAsyncTest_TimeoutWhileProcessing()
        {
            // An upload that never finishes processing is reported with its last observed status once the retry delays
            // are used up.

            // Listing requests by polling round:
            //   Round 1 (requests 1-2):   from the beginning; A is processing
            //   Rounds 2-4 (requests 3-8): each round start is A's last observed update; A is still processing, and the retry
            //                              delays are used up after round 4
            _fakeUploads.Add("a", "processing", 100);
            // Only three delays, so that the SDK gives up after the third wait
            _proKnow.Uploads.RetryDelays = new List<int> { 1, 1, 1 };

            var results = await _proKnow.Uploads.GetUploadProcessingResultsAsync(_workspaceItem, UploadResults("a"));

            Assert.AreEqual("a", results.Results.Single().Id);
            Assert.AreEqual("processing", results.Results.Single().Status);
            Assert.IsTrue(results.WereRetryDelaysExhausted);
        }

        [TestMethod]
        public async Task GetUploadProcessingResultsAsyncTest_UnlistedUploadFoundByPeriodicRescan()
        {
            // A and B are requested, but only B is initially visible.  A becomes visible with an updated_at earlier than B's
            // last observed update, so rounds starting at B cannot find A.  A periodic rescan from the beginning finds A eventually.

            // Listing requests by polling round:
            //   Round 1 (requests 1-2):      from the beginning; returns B, then an empty page
            //   Rounds 2-10 (requests 3-20): each starts at B's last observed update and returns B, then an empty page;
            //                                A becomes visible before request 4 but remains behind the round start
            //   Round 11 (request 21):       rescans from the beginning; returns A and B, which completes before request 21
            _fakeUploads.Add("a", "completed", 5, visible: false);
            _fakeUploads.Add("b", "processing", 20);
            _fakeUploads.OnRequest = n =>
            {
                if (n == 4)
                {
                    _fakeUploads.SetVisible("a", true);
                }
                if (n == 21)
                {
                    _fakeUploads.Set("b", "completed", 21);
                }
            };
            // The rescan is in round 11 and A does not resolve before then, so 10 waits are needed; allow extra so that the
            // test does not give up before the rescan
            _proKnow.Uploads.RetryDelays = Enumerable.Repeat(1, 25).ToList();

            var results = await _proKnow.Uploads.GetUploadProcessingResultsAsync(_workspaceItem, UploadResults("a", "b"));

            Assert.AreEqual(2, results.Results.Count);
            CollectionAssert.AreEquivalent(new[] { "a", "b" }, results.Results.Select(t => t.Id).ToArray());
            Assert.IsTrue(results.Results.All(t => t.Status == "completed"));

            // Only the first round and the periodic rescan start from the beginning.  Each intervening round starts at B's
            // last observed update.
            Assert.AreEqual(21, _fakeUploads.Queries.Count);
            Assert.IsNull(_fakeUploads.Queries[0].Updated);
            Assert.IsNull(_fakeUploads.Queries[0].After);
            for (var i = 2; i < 20; i += 2)
            {
                Assert.AreEqual(20, _fakeUploads.Queries[i].Updated);
                Assert.IsNull(_fakeUploads.Queries[i].After);
            }
            Assert.IsNull(_fakeUploads.Queries[20].Updated);
            Assert.IsNull(_fakeUploads.Queries[20].After);
            Assert.AreEqual(2, _fakeUploads.Queries[20].Returned);
        }

        [TestMethod]
        public async Task GetUploadProcessingResultsAsyncTest_StatusChangeAtPageCursorTimestamp()
        {
            // A's completion has a later updated_at than its processing record, but the same updated_at as B, an unrequested
            // upload with a larger ID.  Records with the same updated_at are ordered by ID, so a query that continues after B
            // would skip A's completion.

            // Listing requests by polling round:
            //   Round 1 (requests 1-2): from the beginning; returns A and B.  A's completion becomes visible before
            //                           request 2, but a query that continues after B does not return it
            //   Round 2 (request 3):    round start is A's last observed update; returns A's completion
            _fakeUploads.Add("a", "processing", 100);
            _fakeUploads.Add("b", "completed", 200);
            _fakeUploads.OnRequest = n =>
            {
                if (n == 2)
                {
                    _fakeUploads.Set("a", "completed", 200);
                }
            };

            var results = await _proKnow.Uploads.GetUploadProcessingResultsAsync(_workspaceItem, UploadResults("a"));

            Assert.AreEqual("completed", results.Results.Single(t => t.Id == "a").Status);

            Assert.AreEqual(3, _fakeUploads.Queries.Count);

            // Request 2 continues after B at the same timestamp as A's completion and does not return it
            Assert.AreEqual(200, _fakeUploads.Queries[1].Updated);
            Assert.AreEqual("b", _fakeUploads.Queries[1].After);
            Assert.AreEqual(0, _fakeUploads.Queries[1].Returned);

            // Round 2 starts at A's last observed update
            Assert.AreEqual(100, _fakeUploads.Queries[2].Updated);
            Assert.IsNull(_fakeUploads.Queries[2].After);
        }

        /// <summary>
        /// Creates the upload results that a caller would have after uploading files with the specified upload IDs
        /// </summary>
        private static IList<UploadResult> UploadResults(params string[] uploadIds)
        {
            return uploadIds.Select(t => new UploadResult(t, $"{t}.dcm", "uploading")).ToList();
        }
    }
}
