using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;

namespace Unimetry.Internal
{
    internal static class JsonEscaper
    {
        public static void AppendEscaped(JsonText builder, string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            for (var index = 0; index < value.Length; index++)
            {
                var character = value[index];
                switch (character)
                {
                    case '\\':
                        builder.Append("\\\\");
                        break;
                    case '"':
                        builder.Append("\\\"");
                        break;
                    case '\n':
                        builder.Append("\\n");
                        break;
                    case '\r':
                        builder.Append("\\r");
                        break;
                    case '\t':
                        builder.Append("\\t");
                        break;
                    default:
                        if (character < 32)
                        {
                            builder.Append("\\u");
                            builder.AppendHex4((int)character);
                        }
                        else
                        {
                            builder.Append(character);
                        }

                        break;
                }
            }
        }
    }

    internal static class OtlpJsonWriter
    {
        public static string BuildLogsPayload(
            IReadOnlyList<PendingExport> items,
            UnimetryOptions options)
        {
            return BuildLogsPayload(items, null, 0, options);
        }

        public static string BuildLogsPayload(
            IReadOnlyList<PendingExport> items,
            EventRecord[] events,
            int eventCount,
            UnimetryOptions options)
        {
            var errorCount = items == null ? 0 : items.Count;
            if (eventCount < 0)
            {
                eventCount = 0;
            }

            if (events == null || eventCount > events.Length)
            {
                eventCount = events == null ? 0 : events.Length;
            }

            var observedTimeUnixNano = eventCount > 0 ? EventClock.UnixNano() : 0L;
            using var builder = new JsonText(1024 + errorCount * 1024 + eventCount * 512);
            builder.Append("{\"resourceLogs\":[");

            ResourceSnapshot fallback = null;
            var resources = new List<ResourceSnapshot>();
            for (var index = 0; index < errorCount; index++)
            {
                if (!items[index].SkipLog)
                {
                    AddResource(resources, ResolveResource(ref fallback, items[index].Resource, options));
                }
            }

            for (var index = 0; index < eventCount; index++)
            {
                AddResource(resources, ResolveResource(ref fallback, events[index].Resource, options));
            }

            for (var resourceIndex = 0; resourceIndex < resources.Count; resourceIndex++)
            {
                if (resourceIndex > 0)
                {
                    builder.Append(',');
                }

                var resource = resources[resourceIndex];
                builder.Append("{\"resource\":{\"attributes\":");
                AppendResourceAttributes(builder, resource);
                builder.Append("},\"scopeLogs\":[{\"scope\":{\"name\":\"Unimetry\",\"version\":\"0.13.0\"},\"logRecords\":[");
                var writtenLogs = 0;
                for (var index = 0; index < errorCount; index++)
                {
                    if (items[index].SkipLog || !ResourceSnapshot.Equivalent(ResolveResource(ref fallback, items[index].Resource, options), resource))
                    {
                        continue;
                    }

                    if (writtenLogs++ > 0)
                    {
                        builder.Append(',');
                    }

                    AppendLogRecord(builder, items[index]);
                }

                for (var index = 0; index < eventCount; index++)
                {
                    if (!ResourceSnapshot.Equivalent(ResolveResource(ref fallback, events[index].Resource, options), resource))
                    {
                        continue;
                    }

                    if (writtenLogs++ > 0)
                    {
                        builder.Append(',');
                    }

                    AppendEventRecord(builder, events[index], observedTimeUnixNano);
                }

                builder.Append("]}]}");
            }

            builder.Append("]}");
            return builder.ToPayload();
        }

        public static string BuildTracesPayload(
            IReadOnlyList<PendingExport> items,
            UnimetryOptions options)
        {
            using var builder = new JsonText(1024 + (items == null ? 0 : items.Count) * 1024);
            builder.Append("{\"resourceSpans\":[");
            ResourceSnapshot fallback = null;
            var resources = new List<ResourceSnapshot>();
            for (var index = 0; index < items.Count; index++)
            {
                if (items[index].IncludeSpan)
                {
                    AddResource(resources, ResolveResource(ref fallback, items[index].Resource, options));
                }
            }

            for (var resourceIndex = 0; resourceIndex < resources.Count; resourceIndex++)
            {
                if (resourceIndex > 0)
                {
                    builder.Append(',');
                }

                var resource = resources[resourceIndex];
                builder.Append("{\"resource\":{\"attributes\":");
                AppendResourceAttributes(builder, resource);
                builder.Append("},\"scopeSpans\":[{\"scope\":{\"name\":\"Unimetry\",\"version\":\"0.13.0\"},\"spans\":[");
                var first = true;
                for (var index = 0; index < items.Count; index++)
                {
                    if (!items[index].IncludeSpan ||
                        !ResourceSnapshot.Equivalent(ResolveResource(ref fallback, items[index].Resource, options), resource))
                    {
                        continue;
                    }

                    if (!first)
                    {
                        builder.Append(',');
                    }

                    AppendSpan(builder, items[index]);
                    first = false;
                }

                builder.Append("]}]}");
            }

            builder.Append("]}");
            return builder.ToPayload();
        }

        private static void AppendResourceAttributes(JsonText builder, ResourceSnapshot resource)
        {
            var attributes = new AttributeWriter(builder);
            if (resource?.Attributes != null)
            {
                for (var index = 0; index < resource.Attributes.Length; index++)
                {
                    var pair = resource.Attributes[index];
                    if (pair != null)
                    {
                        attributes.WriteString(pair.Key, pair.Value);
                    }
                }
            }

            attributes.Complete();
        }

        private static void AppendLogRecord(JsonText builder, PendingExport item)
        {
            Enum.TryParse(item.Severity, out CapturedErrorSeverity severity);
            var mappedSeverity = SeverityMapping.FromCapturedError(severity);

            builder.Append('{');
            builder.Append("\"timeUnixNano\":\"");
            builder.Append(item.CapturedAtUnixNano);
            builder.Append("\",\"observedTimeUnixNano\":\"");
            builder.Append(item.CapturedAtUnixNano);
            builder.Append("\",\"severityNumber\":");
            builder.Append(mappedSeverity.Number);
            builder.Append(",\"severityText\":\"");
            builder.Append(mappedSeverity.Text);
            builder.Append("\",\"traceId\":\"");
            builder.Append(item.TraceId);
            builder.Append("\",\"spanId\":\"");
            builder.Append(item.SpanId);
            builder.Append("\",\"body\":{\"stringValue\":\"");
            JsonEscaper.AppendEscaped(builder, item.Message);
            builder.Append("\"},\"attributes\":");
            AppendErrorAttributes(builder, item);
            builder.Append('}');
        }

        private static void AppendSpan(JsonText builder, PendingExport item)
        {
            var endTime = item.CapturedAtUnixNano;
            var startTime = item.StartUnixNano > 0 && item.StartUnixNano <= endTime
                ? item.StartUnixNano
                : endTime;
            var statusCode = item.SpanStatusCode == 1 || item.SpanStatusCode == 2 ? item.SpanStatusCode : 2;

            builder.Append('{');
            builder.Append("\"traceId\":\"");
            builder.Append(item.TraceId);
            builder.Append("\",\"spanId\":\"");
            builder.Append(item.SpanId);
            builder.Append("\",\"parentSpanId\":\"");
            JsonEscaper.AppendEscaped(builder, item.ParentSpanId);
            builder.Append("\",\"name\":\"");
            JsonEscaper.AppendEscaped(builder, string.IsNullOrEmpty(item.SpanName) ? "unity.error" : item.SpanName);
            builder.Append("\",\"kind\":1");
            builder.Append(",\"startTimeUnixNano\":\"");
            builder.Append(startTime);
            builder.Append("\",\"endTimeUnixNano\":\"");
            builder.Append(endTime);
            builder.Append("\",\"status\":{\"code\":");
            builder.Append(statusCode);
            builder.Append(",\"message\":\"");
            JsonEscaper.AppendEscaped(builder, item.Message);
            builder.Append("\"},\"attributes\":");
            AppendErrorAttributes(builder, item);
            if (statusCode != 1)
            {
                builder.Append(",\"events\":[{\"timeUnixNano\":\"");
                builder.Append(endTime);
                builder.Append("\",\"name\":\"exception\",\"attributes\":");
                AppendExceptionEventAttributes(builder, item);
                builder.Append("}]");
            }

            builder.Append('}');
        }

        private static void AppendEventRecord(
            JsonText builder,
            EventRecord item,
            long observedTimeUnixNano)
        {
            var mappedSeverity = SeverityMapping.FromEventSeverity(item.SeverityNumber);
            var duration = item.EndUnixNano - item.StartUnixNano;
            if (duration < 0)
            {
                duration = 0;
            }

            builder.Append('{');
            builder.Append("\"timeUnixNano\":\"");
            builder.Append(item.StartUnixNano);
            builder.Append("\",\"observedTimeUnixNano\":\"");
            builder.Append(observedTimeUnixNano);
            builder.Append("\",\"severityNumber\":");
            builder.Append(mappedSeverity.Number);
            builder.Append(",\"severityText\":\"");
            builder.Append(mappedSeverity.Text);
            builder.Append("\",\"eventName\":\"");
            JsonEscaper.AppendEscaped(builder, item.Name);
            builder.Append("\",\"body\":{\"stringValue\":\"");
            JsonEscaper.AppendEscaped(builder, item.Name);
            builder.Append("\"}");
            if (item.DroppedTags > 0)
            {
                builder.Append(",\"droppedAttributesCount\":\"");
                builder.Append(item.DroppedTags);
                builder.Append('"');
            }

            builder.Append(",\"attributes\":");
            AppendEventAttributes(builder, item, duration);
            builder.Append('}');
        }

        private static void AppendEventAttributes(JsonText builder, EventRecord item, long durationNanos)
        {
            var attributes = new AttributeWriter(builder);
            attributes.WriteInt("unimetry.event.duration_ns", durationNanos);
            if (!string.IsNullOrEmpty(item.ExceptionType))
            {
                attributes.WriteString("exception.type", item.ExceptionType);
                attributes.WriteString("exception.message", item.ExceptionMessage);
                attributes.WriteString("exception.stacktrace", item.ExceptionStack);
                attributes.WriteBool("exception.escaped", item.ExceptionEscaped);
            }

            var tagCount = item.TagCount;
            if (item.Tags != null && tagCount > item.Tags.Length)
            {
                tagCount = item.Tags.Length;
            }

            for (var index = 0; index < tagCount; index++)
            {
                WriteEventTag(attributes, item.Tags[index]);
            }

            var commonCount = item.CommonTagCount;
            if (item.CommonTags != null)
            {
                if (commonCount > item.CommonTags.Length)
                {
                    commonCount = item.CommonTags.Length;
                }

                for (var index = 0; index < commonCount; index++)
                {
                    WriteEventTag(attributes, item.CommonTags[index]);
                }
            }

            attributes.Complete();
        }

        private static void WriteEventTag(AttributeWriter attributes, EventTag tag)
        {
            switch (tag.Kind)
            {
                case EventTagKind.String:
                    attributes.WriteString(tag.Key, tag.Text, allowEmpty: true);
                    break;
                case EventTagKind.Bool:
                    attributes.WriteBool(tag.Key, tag.Bits != 0);
                    break;
                case EventTagKind.Int:
                case EventTagKind.Long:
                    attributes.WriteInt(tag.Key, tag.Bits);
                    break;
                case EventTagKind.Double:
                    attributes.WriteDouble(tag.Key, tag.ReadDouble());
                    break;
            }
        }

        private static void AppendErrorAttributes(JsonText builder, PendingExport item)
        {
            var attributes = new AttributeWriter(builder);
            attributes.WriteString("unimetry.source", item.Source);
            attributes.WriteString("unimetry.fingerprint", item.Fingerprint);
            attributes.WriteString("thread.name", item.ThreadName);
            attributes.WriteBool("exception.escaped", item.IsTerminating);
            attributes.WriteString("exception.type", item.ExceptionType);
            attributes.WriteString("exception.message", item.Message);
            attributes.WriteString("exception.stacktrace", item.StackTrace);
            AppendBaggage(attributes, item.Baggage);
            if (string.Equals(item.RecordType, CrashRecord.Type, StringComparison.Ordinal))
            {
                attributes.WriteString("unimetry.record_type", CrashRecord.Type);
                attributes.WriteString("crash.signal", item.Signal);
                attributes.WriteString("crash.registers", item.Registers);
                attributes.WriteString("crash.breadcrumbs", item.Breadcrumbs);
                attributes.WriteString("device.model", item.DeviceModel);
                attributes.WriteString("os.type", item.OsType);
                attributes.WriteString("app.build_id", item.BuildId);
                attributes.WriteString("crash.minidump_file", item.MinidumpFile);
                if (item.MinidumpBytes > 0)
                {
                    attributes.WriteInt("crash.minidump_bytes", item.MinidumpBytes);
                }
            }

            attributes.Complete();
        }

        public static string BuildMetricsPayload(
            UnimetryOptions options,
            long timeUnixNano,
            double framesPerSecond,
            long usedBytes,
            double startupSeconds)
        {
            return BuildMetricsPayload(null, options, timeUnixNano, framesPerSecond, usedBytes, startupSeconds);
        }

        public static string BuildMetricsPayload(
            ResourceSnapshot resource,
            UnimetryOptions options,
            long timeUnixNano,
            double framesPerSecond,
            long usedBytes,
            double startupSeconds,
            MetricBatch metricBatch = null)
        {
            var metricCount = metricBatch?.Metrics == null ? 0 : metricBatch.Metrics.Count;
            using var builder = new JsonText(1024 + metricCount * 768);
            builder.Append("{\"resourceMetrics\":[{\"resource\":{\"attributes\":");
            AppendResourceAttributes(builder, resource ?? ResourceSnapshot.FromOptions(options));
            builder.Append("},\"scopeMetrics\":[{\"scope\":{\"name\":\"Unimetry\",\"version\":\"0.13.0\"},\"metrics\":[");
            var written = 0;
            if (options.CaptureBuiltInMetrics &&
                !double.IsNaN(framesPerSecond) &&
                !double.IsInfinity(framesPerSecond) &&
                framesPerSecond >= 0)
            {
                AppendGauge(builder, "unity.fps", framesPerSecond, timeUnixNano, ref written);
            }

            if (options.CaptureBuiltInMetrics && usedBytes >= 0)
            {
                AppendGauge(builder, "unity.memory.used_bytes", usedBytes, timeUnixNano, ref written);
            }

            if (options.CaptureBuiltInMetrics &&
                !double.IsNaN(startupSeconds) &&
                startupSeconds >= 0)
            {
                AppendGauge(builder, "unity.startup.duration_s", startupSeconds, timeUnixNano, ref written);
            }

            if (options.CaptureMetricLimitCounters && metricBatch != null)
            {
                if (metricBatch.InstrumentLimitReached)
                {
                    AppendInternalCounter(
                        builder,
                        MetricBuffer.InstrumentLimitMetricName,
                        metricBatch.StartTimeUnixNano,
                        metricBatch.TimeUnixNano,
                        ref written);
                }

                if (metricBatch.AttributeLimitReached)
                {
                    AppendInternalCounter(
                        builder,
                        MetricBuffer.AttributeLimitMetricName,
                        metricBatch.StartTimeUnixNano,
                        metricBatch.TimeUnixNano,
                        ref written);
                }
            }

            if (metricBatch?.Metrics != null)
            {
                for (var index = 0; index < metricBatch.Metrics.Count; index++)
                {
                    var metric = metricBatch.Metrics[index];
                    if (metric.Kind == MetricKind.Counter || metric.Kind == MetricKind.UpDownCounter)
                    {
                        AppendSum(
                            builder,
                            metric,
                            metricBatch.StartTimeUnixNano,
                            metricBatch.TimeUnixNano,
                            metric.Kind == MetricKind.Counter,
                            ref written);
                    }
                    else if (metric.Kind == MetricKind.Gauge)
                    {
                        AppendApplicationGauge(builder, metric, metricBatch.TimeUnixNano, ref written);
                    }
                    else if (metric.Kind == MetricKind.Histogram)
                    {
                        AppendHistogram(
                            builder,
                            metric,
                            metricBatch.StartTimeUnixNano,
                            metricBatch.TimeUnixNano,
                            ref written);
                    }
                }
            }

            builder.Append("]}]}]}");
            return builder.ToPayload();
        }

        private static ResourceSnapshot ResolveResource(
            ref ResourceSnapshot fallback,
            ResourceSnapshot candidate,
            UnimetryOptions options)
        {
            if (candidate != null)
            {
                return candidate;
            }

            if (fallback == null)
            {
                fallback = ResourceSnapshot.ForLegacyRecord(options);
            }

            return fallback;
        }

        private static void AddResource(List<ResourceSnapshot> resources, ResourceSnapshot candidate)
        {
            for (var index = 0; index < resources.Count; index++)
            {
                if (ResourceSnapshot.Equivalent(resources[index], candidate))
                {
                    return;
                }
            }

            resources.Add(candidate);
        }

        private static void AppendGauge(
            JsonText builder,
            string name,
            double value,
            long timeUnixNano,
            ref int written)
        {
            if (written > 0)
            {
                builder.Append(',');
            }

            written++;
            builder.Append("{\"name\":\"");
            JsonEscaper.AppendEscaped(builder, name);
            builder.Append("\",\"gauge\":{\"dataPoints\":[{\"timeUnixNano\":\"");
            builder.Append(timeUnixNano);
            builder.Append("\",\"asDouble\":");
            builder.Append(value);
            builder.Append("}]}}");
        }

        private static void AppendInternalCounter(
            JsonText builder,
            string name,
            long startTimeUnixNano,
            long timeUnixNano,
            ref int written)
        {
            if (written > 0)
            {
                builder.Append(',');
            }

            written++;
            builder.Append("{\"name\":\"");
            JsonEscaper.AppendEscaped(builder, name);
            builder.Append("\",\"sum\":{\"aggregationTemporality\":1,\"isMonotonic\":true,\"dataPoints\":[{");
            AppendMetricTimes(builder, startTimeUnixNano, timeUnixNano);
            builder.Append(",\"asInt\":\"1\"}]}}");
        }

        private static void AppendSum(
            JsonText builder,
            MetricSnapshot metric,
            long startTimeUnixNano,
            long timeUnixNano,
            bool isMonotonic,
            ref int written)
        {
            AppendMetricPrefix(builder, metric, ref written);
            builder.Append("\"sum\":{\"aggregationTemporality\":1,\"isMonotonic\":");
            builder.Append(isMonotonic ? "true" : "false");
            builder.Append(",\"dataPoints\":[{");
            AppendMetricTimes(builder, startTimeUnixNano, timeUnixNano);
            AppendMetricAttributes(builder, metric);
            builder.Append(",\"asDouble\":");
            builder.Append(metric.Sum);
            builder.Append("}]}}");
        }

        private static void AppendApplicationGauge(
            JsonText builder,
            MetricSnapshot metric,
            long timeUnixNano,
            ref int written)
        {
            AppendMetricPrefix(builder, metric, ref written);
            builder.Append("\"gauge\":{\"dataPoints\":[{\"timeUnixNano\":\"");
            builder.Append(timeUnixNano);
            builder.Append('"');
            AppendMetricAttributes(builder, metric);
            builder.Append(",\"asDouble\":");
            builder.Append(metric.Sum);
            builder.Append("}]}}");
        }

        private static void AppendHistogram(
            JsonText builder,
            MetricSnapshot metric,
            long startTimeUnixNano,
            long timeUnixNano,
            ref int written)
        {
            AppendMetricPrefix(builder, metric, ref written);
            builder.Append("\"histogram\":{\"aggregationTemporality\":1,\"dataPoints\":[{");
            AppendMetricTimes(builder, startTimeUnixNano, timeUnixNano);
            AppendMetricAttributes(builder, metric);
            builder.Append(",\"count\":\"");
            builder.Append(metric.Count);
            builder.Append("\",\"sum\":");
            builder.Append(metric.Sum);
            builder.Append(",\"bucketCounts\":[");
            for (var index = 0; index < metric.BucketCounts.Length; index++)
            {
                if (index > 0)
                {
                    builder.Append(',');
                }

                builder.Append('\"');
                builder.Append(metric.BucketCounts[index]);
                builder.Append('\"');
            }

            builder.Append("],\"explicitBounds\":[");
            for (var index = 0; index < metric.ExplicitBounds.Length; index++)
            {
                if (index > 0)
                {
                    builder.Append(',');
                }

                builder.Append(metric.ExplicitBounds[index]);
            }

            builder.Append("],\"min\":");
            builder.Append(metric.Min);
            builder.Append(",\"max\":");
            builder.Append(metric.Max);
            builder.Append("}]}}");
        }

        private static void AppendMetricPrefix(
            JsonText builder,
            MetricSnapshot metric,
            ref int written)
        {
            if (written > 0)
            {
                builder.Append(',');
            }

            written++;
            builder.Append("{\"name\":\"");
            JsonEscaper.AppendEscaped(builder, metric.Name);
            builder.Append('\"');
            if (!string.IsNullOrEmpty(metric.Unit))
            {
                builder.Append(",\"unit\":\"");
                JsonEscaper.AppendEscaped(builder, metric.Unit);
                builder.Append('\"');
            }

            builder.Append(',');
        }

        private static void AppendMetricTimes(
            JsonText builder,
            long startTimeUnixNano,
            long timeUnixNano)
        {
            builder.Append("\"startTimeUnixNano\":\"");
            builder.Append(startTimeUnixNano);
            builder.Append("\",\"timeUnixNano\":\"");
            builder.Append(timeUnixNano);
            builder.Append('\"');
        }

        private static void AppendMetricAttributes(JsonText builder, MetricSnapshot metric)
        {
            if (metric.Attributes == null || metric.AttributeCount <= 0)
            {
                return;
            }

            var count = Math.Min(metric.AttributeCount, metric.Attributes.Length);
            builder.Append(",\"attributes\":");
            var attributes = new AttributeWriter(builder);
            for (var index = 0; index < count; index++)
            {
                WriteEventTag(attributes, metric.Attributes[index]);
            }

            attributes.Complete();
        }

        private static void AppendBaggage(AttributeWriter attributes, string baggage)
        {
            if (string.IsNullOrEmpty(baggage) || attributes == null)
            {
                return;
            }

            var lines = baggage.Split('\n');
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                var split = line.IndexOf('=');
                if (split <= 0 || split >= line.Length - 1)
                {
                    continue;
                }

                attributes.WriteString(line.Substring(0, split), line.Substring(split + 1));
            }
        }

        private static void AppendExceptionEventAttributes(JsonText builder, PendingExport item)
        {
            var attributes = new AttributeWriter(builder);
            attributes.WriteString("exception.type", item.ExceptionType);
            attributes.WriteString("exception.message", item.Message);
            attributes.WriteString("exception.stacktrace", item.StackTrace);
            attributes.Complete();
        }

        private sealed class AttributeWriter
        {
            private readonly JsonText builder;
            private bool hasItems;

            public AttributeWriter(JsonText builder)
            {
                this.builder = builder;
                builder.Append('[');
            }

            public void WriteString(string key, string value)
            {
                WriteString(key, value, allowEmpty: false);
            }

            public void WriteString(string key, string value, bool allowEmpty)
            {
                if (string.IsNullOrWhiteSpace(key) || (!allowEmpty && string.IsNullOrEmpty(value)))
                {
                    return;
                }

                if (value == null)
                {
                    value = string.Empty;
                }

                AppendSeparator();
                builder.Append("{\"key\":\"");
                JsonEscaper.AppendEscaped(builder, key);
                builder.Append("\",\"value\":{\"stringValue\":\"");
                JsonEscaper.AppendEscaped(builder, value);
                builder.Append("\"}}");
            }

            public void WriteInt(string key, long value)
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    return;
                }

                AppendSeparator();
                builder.Append("{\"key\":\"");
                JsonEscaper.AppendEscaped(builder, key);
                builder.Append("\",\"value\":{\"intValue\":\"");
                builder.Append(value);
                builder.Append("\"}}");
            }

            public void WriteDouble(string key, double value)
            {
                if (string.IsNullOrWhiteSpace(key) || double.IsNaN(value) || double.IsInfinity(value))
                {
                    return;
                }

                AppendSeparator();
                builder.Append("{\"key\":\"");
                JsonEscaper.AppendEscaped(builder, key);
                builder.Append("\",\"value\":{\"doubleValue\":");
                builder.Append(value);
                builder.Append("}}");
            }

            public void WriteBool(string key, bool value)
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    return;
                }

                AppendSeparator();
                builder.Append("{\"key\":\"");
                JsonEscaper.AppendEscaped(builder, key);
                builder.Append("\",\"value\":{\"boolValue\":");
                builder.Append(value ? "true" : "false");
                builder.Append("}}");
            }

            public void Complete()
            {
                builder.Append(']');
            }

            private void AppendSeparator()
            {
                if (hasItems)
                {
                    builder.Append(',');
                }

                hasItems = true;
            }
        }
    }

    /// <summary>
    /// Builds one JSON payload in a pooled character buffer so export does not allocate intermediate strings.
    /// </summary>
    internal sealed class JsonText : IDisposable
    {
        private char[] buffer;
        private int length;

        internal JsonText(int capacity)
        {
            if (capacity < 256)
            {
                capacity = 256;
            }

            buffer = ArrayPool<char>.Shared.Rent(capacity);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            var rented = buffer;
            if (rented == null)
            {
                return;
            }

            buffer = null;
            length = 0;
            ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }

        internal string ToPayload()
        {
            return new string(buffer, 0, length);
        }

        internal void Append(char value)
        {
            Ensure(1);
            buffer[length++] = value;
        }

        internal void Append(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            Ensure(value.Length);
            value.CopyTo(0, buffer, length, value.Length);
            length += value.Length;
        }

        internal void Append(long value)
        {
            Ensure(20);
            if (!value.TryFormat(buffer.AsSpan(length), out var written, default, CultureInfo.InvariantCulture))
            {
                Append(value.ToString(CultureInfo.InvariantCulture));
                return;
            }

            length += written;
        }

        internal void Append(double value)
        {
            Ensure(64);
            if (!value.TryFormat(buffer.AsSpan(length), out var written, "R", CultureInfo.InvariantCulture))
            {
                Append(value.ToString("R", CultureInfo.InvariantCulture));
                return;
            }

            length += written;
        }

        internal void AppendHex4(int value)
        {
            Ensure(8);
            if (!value.TryFormat(buffer.AsSpan(length), out var written, "x4", CultureInfo.InvariantCulture))
            {
                Append(value.ToString("x4", CultureInfo.InvariantCulture));
                return;
            }

            length += written;
        }

        private void Ensure(int additional)
        {
            if (buffer.Length - length >= additional)
            {
                return;
            }

            var needed = length + additional;
            var size = buffer.Length * 2;
            if (size < needed)
            {
                size = needed;
            }

            var grown = ArrayPool<char>.Shared.Rent(size);
            Array.Copy(buffer, 0, grown, 0, length);
            ArrayPool<char>.Shared.Return(buffer, clearArray: true);
            buffer = grown;
        }
    }
}
