using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Unimetry
{
    /// <summary>
    /// Records OpenTelemetry events with a start and end time.
    /// </summary>
    /// <remarks>
    /// When Unimetry is not initialized, or <see cref="UnimetryOptions.CaptureEvents"/> is false,
    /// <see cref="Begin"/>, <see cref="Start"/>, and <see cref="Write"/> return without allocating.
    /// </remarks>
    public static class UnimetryEvent
    {
        /// <summary>
        /// Non-zero while event capture is active. Woven methods branch on this field.
        /// </summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static volatile int EventEnabled;

        /// <summary>
        /// Gets whether event capture is currently recording.
        /// </summary>
        public static bool IsEnabled
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => EventEnabled != 0;
        }

        /// <summary>
        /// Starts a synchronous event scope. The returned value allocates nothing when capture is disabled.
        /// </summary>
        /// <param name="name">Event name stored in the OTLP <c>eventName</c> field.</param>
        /// <returns>A scope that completes the event when disposed.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static EventScope Begin(string name)
        {
            return new EventScope(Start(name));
        }

        /// <summary>
        /// Starts an event that can cross an await. Returns <see langword="null"/> when capture is disabled,
        /// which <c>using</c> treats as a no-op.
        /// </summary>
        /// <param name="name">Event name stored in the OTLP <c>eventName</c> field.</param>
        /// <returns>A pooled handle, or <see langword="null"/> when capture is disabled.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static EventHandle Start(string name)
        {
            if (EventEnabled == 0 || string.IsNullOrEmpty(name))
            {
                return null;
            }

            return Internal.EventHandlePool.Rent(name, Internal.EventClock.Timestamp(), Internal.EventClock.UnixNano());
        }

        /// <summary>
        /// Starts an event at the specified start time, for example when resending an event recorded earlier.
        /// </summary>
        /// <param name="name">Event name stored in the OTLP <c>eventName</c> field.</param>
        /// <param name="startUnixNano">
        /// Start time in Unix epoch nanoseconds. A value less than or equal to zero uses the current time.
        /// </param>
        /// <returns>A pooled handle, or <see langword="null"/> when capture is disabled.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static EventHandle Start(string name, long startUnixNano)
        {
            if (EventEnabled == 0 || string.IsNullOrEmpty(name))
            {
                return null;
            }

            if (startUnixNano <= 0)
            {
                startUnixNano = Internal.EventClock.UnixNano();
            }

            return Internal.EventHandlePool.Rent(name, Internal.EventClock.Timestamp(), startUnixNano);
        }

        /// <summary>
        /// Starts an event at the specified start time, for example when resending an event recorded earlier.
        /// </summary>
        /// <param name="name">Event name stored in the OTLP <c>eventName</c> field.</param>
        /// <param name="startTime">
        /// Start time converted to UTC Unix epoch nanoseconds. A value at or before the Unix epoch uses the current time.
        /// </param>
        /// <returns>A pooled handle, or <see langword="null"/> when capture is disabled.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static EventHandle Start(string name, DateTimeOffset startTime)
        {
            var ticksSinceUnixEpoch = startTime.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks;
            var startUnixNano = ticksSinceUnixEpoch <= 0
                ? 0L
                : ticksSinceUnixEpoch > long.MaxValue / 100L
                    ? long.MaxValue
                    : ticksSinceUnixEpoch * 100L;
            return Start(name, startUnixNano);
        }

        /// <summary>
        /// Records a point event whose start and end times are the same.
        /// </summary>
        /// <param name="name">Event name stored in the OTLP <c>eventName</c> field.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Write(string name)
        {
            if (EventEnabled == 0 || string.IsNullOrEmpty(name))
            {
                return;
            }

            Internal.EventPipeline.PublishPoint(name, Internal.EventClock.UnixNano(), UnimetrySeverity.Info);
        }

        /// <summary>
        /// Records a point event at <paramref name="severity"/>.
        /// A value outside <see cref="UnimetrySeverity"/> is recorded as <see cref="UnimetrySeverity.Info"/>.
        /// </summary>
        /// <param name="name">Event name stored in the OTLP <c>eventName</c> field.</param>
        /// <param name="severity">Severity stored in the OTLP <c>severityNumber</c> field.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Write(string name, UnimetrySeverity severity)
        {
            if (EventEnabled == 0 || string.IsNullOrEmpty(name))
            {
                return;
            }

            if (!UnimetrySeverities.IsDefined(severity))
            {
                severity = UnimetrySeverity.Info;
            }

            Internal.EventPipeline.PublishPoint(name, Internal.EventClock.UnixNano(), severity);
        }

        /// <summary>
        /// Sets a string attribute copied onto every later event.
        /// A <see langword="null"/> value removes the key. An explicit tag with the same key replaces it for that event.
        /// At most eight common attributes are kept.
        /// </summary>
        /// <param name="key">Attribute key, for example <c>user.id</c>.</param>
        /// <param name="value">Attribute value. <see langword="null"/> removes the key.</param>
        public static void SetAttribute(string key, string value)
        {
            Internal.EventAttributes.Set(key, value);
        }

        /// <summary>
        /// Sets a boolean attribute copied onto every later event.
        /// </summary>
        /// <param name="key">Attribute key.</param>
        /// <param name="value">Attribute value.</param>
        public static void SetAttribute(string key, bool value)
        {
            Internal.EventAttributes.Set(key, value);
        }

        /// <summary>
        /// Sets an integer attribute copied onto every later event.
        /// </summary>
        /// <param name="key">Attribute key.</param>
        /// <param name="value">Attribute value.</param>
        public static void SetAttribute(string key, int value)
        {
            Internal.EventAttributes.Set(key, value);
        }

        /// <summary>
        /// Sets a 64-bit integer attribute copied onto every later event.
        /// </summary>
        /// <param name="key">Attribute key.</param>
        /// <param name="value">Attribute value.</param>
        public static void SetAttribute(string key, long value)
        {
            Internal.EventAttributes.Set(key, value);
        }

        /// <summary>
        /// Sets a floating-point attribute copied onto every later event.
        /// </summary>
        /// <param name="key">Attribute key.</param>
        /// <param name="value">Attribute value.</param>
        public static void SetAttribute(string key, double value)
        {
            Internal.EventAttributes.Set(key, value);
        }

        /// <summary>
        /// Removes one common event attribute.
        /// </summary>
        /// <param name="key">Attribute key to remove.</param>
        public static void RemoveAttribute(string key)
        {
            Internal.EventAttributes.Remove(key);
        }

        /// <summary>
        /// Removes every common event attribute.
        /// </summary>
        public static void ClearAttributes()
        {
            Internal.EventAttributes.Clear();
        }

        /// <summary>
        /// Starts an event from woven IL.
        /// </summary>
        /// <param name="name">Event name.</param>
        /// <returns>A pooled handle, or <see langword="null"/> when capture is disabled.</returns>
        [DebuggerHidden]
        [DebuggerStepThrough]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static EventHandle WeaveStart(string name)
        {
            return Start(name);
        }

        /// <summary>
        /// Records a string attribute from woven IL.
        /// </summary>
        /// <param name="handle">Active event handle.</param>
        /// <param name="key">Attribute key.</param>
        /// <param name="value">Attribute value.</param>
        [DebuggerHidden]
        [DebuggerStepThrough]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void WeaveSetTag(EventHandle handle, string key, string value)
        {
            if (handle != null)
            {
                handle.SetTag(key, value);
            }
        }

        /// <summary>
        /// Records a boolean attribute from woven IL.
        /// </summary>
        /// <param name="handle">Active event handle.</param>
        /// <param name="key">Attribute key.</param>
        /// <param name="value">Attribute value.</param>
        [DebuggerHidden]
        [DebuggerStepThrough]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void WeaveSetTag(EventHandle handle, string key, bool value)
        {
            if (handle != null)
            {
                handle.SetTag(key, value);
            }
        }

        /// <summary>
        /// Records an integer attribute from woven IL.
        /// </summary>
        /// <param name="handle">Active event handle.</param>
        /// <param name="key">Attribute key.</param>
        /// <param name="value">Attribute value.</param>
        [DebuggerHidden]
        [DebuggerStepThrough]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void WeaveSetTag(EventHandle handle, string key, int value)
        {
            if (handle != null)
            {
                handle.SetTag(key, value);
            }
        }

        /// <summary>
        /// Records a 64-bit integer attribute from woven IL.
        /// </summary>
        /// <param name="handle">Active event handle.</param>
        /// <param name="key">Attribute key.</param>
        /// <param name="value">Attribute value.</param>
        [DebuggerHidden]
        [DebuggerStepThrough]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void WeaveSetTag(EventHandle handle, string key, long value)
        {
            if (handle != null)
            {
                handle.SetTag(key, value);
            }
        }

        /// <summary>
        /// Records a floating-point attribute from woven IL.
        /// </summary>
        /// <param name="handle">Active event handle.</param>
        /// <param name="key">Attribute key.</param>
        /// <param name="value">Attribute value.</param>
        [DebuggerHidden]
        [DebuggerStepThrough]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void WeaveSetTag(EventHandle handle, string key, double value)
        {
            if (handle != null)
            {
                handle.SetTag(key, value);
            }
        }

        /// <summary>
        /// Records an exception from woven IL.
        /// </summary>
        /// <param name="handle">Active event handle.</param>
        /// <param name="exception">Exception leaving the woven method.</param>
        [DebuggerHidden]
        [DebuggerStepThrough]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void WeaveRecordException(EventHandle handle, Exception exception)
        {
            if (handle != null)
            {
                handle.RecordException(exception);
                handle.ExceptionEscaped = true;
            }
        }

        /// <summary>
        /// Completes an event from woven IL.
        /// </summary>
        /// <param name="handle">Active event handle.</param>
        [DebuggerHidden]
        [DebuggerStepThrough]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void WeaveStop(EventHandle handle)
        {
            if (handle != null)
            {
                handle.Dispose();
            }
        }
    }
}
