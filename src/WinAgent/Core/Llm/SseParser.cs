using System;
using System.Collections.Generic;
using System.Text;

namespace WinAgent.Core.Llm
{
    /// <summary>
    /// Buffered SSE frame parser. Handles TCP chunk boundaries, \r\n, ping events, and [DONE].
    /// </summary>
    public class SseParser
    {
        private readonly List<byte> _buffer = new List<byte>();

        /// <summary>
        /// P2-8:收到 [DONE] 后置 true,调用方(OpenAiClient 主读循环)据此 break,不再重进读循环。
        /// 旧代码 [DONE] 只 yield break 结束本次 DrainFrames 枚举,主循环继续 BeginRead 等 EOF。
        /// </summary>
        public bool DoneReceived { get; private set; }

        /// <summary>
        /// Push a raw byte chunk from the HTTP response. Returns parsed data payloads (may be empty).
        /// </summary>
        public IEnumerable<string> Push(byte[] chunk)
        {
            _buffer.AddRange(chunk);
            return DrainFrames();
        }

        /// <summary>
        /// Call when the stream ends. Flushes any remaining partial frame.
        /// P2-5:旧实现只调 DrainFrames,若最后帧无尾随空行(\n\n)则 TryFindSeparator 失败 → 残留帧被丢弃。
        /// 现在把剩余非空缓冲强制作为最后一帧吐出。
        /// </summary>
        public IEnumerable<string> Flush()
        {
            // 先正常排空所有完整帧
            foreach (var d in DrainFrames()) yield return d;
            // 再强制吐出无尾随空行的残留帧
            if (_buffer.Count > 0)
            {
                var frameBytes = _buffer.ToArray();
                _buffer.Clear();
                var frameText = Encoding.UTF8.GetString(frameBytes).Trim();
                foreach (var d in ExtractData(frameText))
                    yield return d;
            }
        }

        private IEnumerable<string> DrainFrames()
        {
            while (true)
            {
                int separatorPos;
                int separatorLength;
                if (!TryFindSeparator(out separatorPos, out separatorLength))
                    break;

                // Extract frame bytes (everything before the separator)
                var frameBytes = _buffer.GetRange(0, separatorPos);
                // Remove frame + separator from buffer
                _buffer.RemoveRange(0, separatorPos + separatorLength);

                var frameText = Encoding.UTF8.GetString(frameBytes.ToArray()).Trim();
                if (string.IsNullOrEmpty(frameText)) continue;

                foreach (var data in ExtractData(frameText))
                    yield return data;
            }
        }

        /// <summary>从单个 frame 文本解析 data: 行;遇 [DONE] 置 DoneReceived 并终止。</summary>
        private IEnumerable<string> ExtractData(string frameText)
        {
            // Parse SSE lines within the frame
            string data = null;
            foreach (var line in frameText.Split('\n'))
            {
                var trimmed = line.Trim('\r');
                if (string.IsNullOrEmpty(trimmed)) continue;
                if (trimmed.StartsWith(":")) continue; // comment / ping
                if (trimmed.StartsWith("event:")) continue; // we handle data only
                if (trimmed.StartsWith("data:"))
                {
                    var value = trimmed.Substring(5).TrimStart();
                    data = data == null ? value : data + "\n" + value;
                }
            }

            if (data == null) yield break;
            if (data == "[DONE]") { DoneReceived = true; yield break; } // P2-8:标记,调用方据此退出主循环
            yield return data;
        }

        private bool TryFindSeparator(out int position, out int length)
        {
            for (int i = 0; i < _buffer.Count - 1; i++)
            {
                if (_buffer[i] == '\n' && _buffer[i + 1] == '\n')
                {
                    position = i;
                    length = 2;
                    return true;
                }

                if (i < _buffer.Count - 3 &&
                    _buffer[i] == '\r' &&
                    _buffer[i + 1] == '\n' &&
                    _buffer[i + 2] == '\r' &&
                    _buffer[i + 3] == '\n')
                {
                    position = i;
                    length = 4;
                    return true;
                }
            }

            position = -1;
            length = 0;
            return false;
        }
    }
}
