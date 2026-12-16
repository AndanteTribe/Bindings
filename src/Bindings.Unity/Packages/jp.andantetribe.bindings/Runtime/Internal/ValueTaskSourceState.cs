#nullable enable

using System;
using System.Runtime.CompilerServices;

namespace Bindings.Internal
{
    [Flags]
    internal enum ValueTaskSourceState : byte
    {
        None = 0,
        Completed = 1,
        Consumed = 2,
        Canceled = 4,
        Released = Completed | Consumed
    }

    internal static class ValueTaskSourceStateExtensions
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasFlags(this ValueTaskSourceState state, ValueTaskSourceState flags)
            => (state & flags) == flags;
    }
}