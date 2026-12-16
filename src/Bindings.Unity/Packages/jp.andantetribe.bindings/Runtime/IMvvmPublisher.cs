#nullable enable

using System.Threading;
using System.Threading.Tasks;

namespace Bindings
{
    /// <summary>
    /// Defines operations for requesting binding refreshes and publishing messages.
    /// </summary>
    public interface IMvvmPublisher
    {
        /// <summary>
        /// Requests that bindings associated with ViewModel type <typeparamref name="T"/> be refreshed.
        /// </summary>
        /// <typeparam name="T">The ViewModel type whose bindings must be refreshed.</typeparam>
        /// <param name="cancellationToken">
        /// The first request's token cancels the queued binding or signals it to stop once started.
        /// Later requests for the same queued view can cancel only their own wait.
        /// </param>
        /// <returns>Completes with the shared binding, or immediately if the Binder has not started.</returns>
        ValueTask PublishRebindMessageAsync<T>(CancellationToken cancellationToken = default) where T : IViewModel;

        /// <summary>
        /// Invokes matching subscribers in registration order without waiting between subscribers.
        /// </summary>
        /// <typeparam name="T">The message type.</typeparam>
        /// <param name="message">The message to deliver.</param>
        /// <param name="cancellationToken">Skips delivery if already cancelled and signals asynchronous handlers otherwise.</param>
        /// <returns>Completes when all returned operations finish. Await to observe failures or cancellation.</returns>
        /// <remarks>
        /// A synchronous throw stops further dispatch. After all started operations finish, a single failure
        /// is rethrown unchanged. Multiple failures produce an <see cref="System.AggregateException"/> with
        /// the synchronous throw first, followed by returned failures in registration order. If all failures
        /// are cancellations, only the first cancellation is rethrown.
        /// </remarks>
        ValueTask PublishAsync<T>(T message, CancellationToken cancellationToken = default);
    }
}