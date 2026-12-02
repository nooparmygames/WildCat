using System;
using System.Threading;
using System.Threading.Tasks;
using WildCat.Protocol;

namespace WildCat
{
    /// <summary>Full projection observed at one server revision.</summary>
    public sealed class ViewUpdate<T>
    {
        internal ViewUpdate(Guid epoch, long revision, T value)
        {
            Epoch = epoch;
            Revision = revision;
            Value = value;
        }

        public Guid Epoch { get; }
        public long Revision { get; }
        public T Value { get; }
    }

    /// <summary>Revision-based subscriptions to authorized game projections.</summary>
    public sealed class ViewsClient : FeatureClient
    {
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

        internal ViewsClient(WildCatConnection connection) : base(connection) { }

        /// <summary>
        /// Reads an initial snapshot and polls for replacements until canceled or a request fails.
        /// After reconnecting, start a new subscription to read a fresh snapshot.
        /// </summary>
        public async Task SubscribeAsync<T>(uint viewId, string key, Func<byte[], T> decode,
            Action<ViewUpdate<T>> onSnapshot, CancellationToken cancellationToken)
        {
            if (!Connection.UsesSchemaProtocol)
                throw new InvalidOperationException("Views require the schema endpoint.");
            if (viewId == 0)
                throw new ArgumentOutOfRangeException(nameof(viewId));
            RequireText(key, nameof(key));
            RequireLength(key, nameof(key), WireLimits.MaxKeyLength);
            if (decode == null)
                throw new ArgumentNullException(nameof(decode));
            if (onSnapshot == null)
                throw new ArgumentNullException(nameof(onSnapshot));

            long generation = Connection.GetLoggedInSessionGeneration();

            var request = new ViewControlRequest { ViewId = viewId, Key = key, Epoch = "" };
            while (true)
            {
                ViewFrame update = await Connection.SendRequestAsync<ViewFrame>(WildCatMsgType.ViewControlRequest,
                    request, WildCatMsgType.ViewFrame, true, null, null, false, cancellationToken,
                    expectedSessionGeneration: generation).ConfigureAwait(Connection.CaptureContext);
                cancellationToken.ThrowIfCancellationRequested();
                if (!Connection.IsCurrentSession(generation))
                    throw new WildCatDisconnectedException("The subscription session changed.", DisconnectReason.ResumeFailed);
                if (!Guid.TryParseExact(update.Epoch, "D", out Guid epoch) || epoch == Guid.Empty || update.Revision <= 0 ||
                    (!update.HasSnapshot && (update.Epoch != request.Epoch || update.Revision != request.Revision)))
                    throw new WireFormatException("Invalid view response cursor.");

                if (update.HasSnapshot)
                {
                    if (update.Epoch == request.Epoch && update.Revision <= request.Revision)
                        throw new WireFormatException("The view snapshot did not advance its revision.");
                    var value = new ViewUpdate<T>(epoch, update.Revision, decode(update.Snapshot));
                    await Connection.DispatchAsync(() =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!Connection.IsCurrentSession(generation))
                            throw new WildCatDisconnectedException("The subscription session changed.", DisconnectReason.ResumeFailed);
                        onSnapshot(value);
                    }, cancellationToken).ConfigureAwait(Connection.CaptureContext);
                    request.Epoch = update.Epoch;
                    request.Revision = update.Revision;
                }
                await Connection.DelayAsync(PollInterval, cancellationToken).ConfigureAwait(Connection.CaptureContext);
            }
        }
    }
}
