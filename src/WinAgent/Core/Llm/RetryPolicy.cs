using System;
using System.Collections.Generic;
using System.Net;

namespace WinAgent.Core.Llm
{
    public class RetryPolicy
    {
        public int MaxRetries { get; set; } = 8;
        public int InitialBackoffMs { get; set; } = 1000;
        public int MaxBackoffMs { get; set; } = 128000;

        private static readonly HashSet<int> RetryableStatusCodes = new HashSet<int>
        {
            408, 409, 429, 500, 502, 503, 504
        };

        public bool IsRetryableStatusCode(int statusCode)
        {
            return RetryableStatusCodes.Contains(statusCode);
        }

        public bool IsRetryableException(Exception ex)
        {
            return ex is System.Net.WebException
                || ex is System.Net.Sockets.SocketException
                || ex is System.TimeoutException
                || ex is System.IO.IOException;
        }

        public int GetBackoffMs(int attempt)
        {
            // Exponential: initialBackoff * 2^(attempt-1) + random jitter [0, 1000]
            var baseDelay = InitialBackoffMs * (1 << Math.Min(attempt, 20));
            if (baseDelay < 0 || baseDelay > MaxBackoffMs)
                baseDelay = MaxBackoffMs;
            var jitter = _random.Next(0, 1000);
            return Math.Min(baseDelay + jitter, MaxBackoffMs);
        }

        private static readonly Random _random = new Random();
    }
}
