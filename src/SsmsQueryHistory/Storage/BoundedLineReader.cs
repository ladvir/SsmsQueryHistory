using System;
using System.IO;
using System.Text;

namespace SsmsQueryHistory.Storage
{
    /// <summary>
    /// Čte řádky (oddělené '\n', koncové '\r' se odstraní) s horní mezí délky. Řádek delší než limit se
    /// do paměti nenačte celý: jeho obsah se buď zahodí, nebo – je-li zadán <c>overflowSink</c> – průběžně
    /// předá po kouscích (např. pro beze změny zkopírování při přepisu souboru).
    /// Chrání tak před podvrženým nebo poškozeným souborem s obřím řádkem.
    /// </summary>
    internal sealed class BoundedLineReader
    {
        private readonly TextReader _reader;
        private readonly int _maxChars;
        private readonly char[] _buffer = new char[16384];
        private readonly StringBuilder _line = new StringBuilder();
        private int _position;
        private int _length;

        public BoundedLineReader(TextReader reader, int maxChars)
        {
            _reader = reader ?? throw new ArgumentNullException(nameof(reader));
            _maxChars = maxChars > 0 ? maxChars : int.MaxValue;
        }

        /// <summary>
        /// Přečte další řádek. Vrací false na konci souboru. U příliš dlouhého řádku je <paramref name="line"/>
        /// null a <paramref name="oversized"/> true; jeho obsah (bez '\n') dostane <paramref name="overflowSink"/>.
        /// </summary>
        public bool TryReadLine(out string line, out bool oversized, Action<char[], int, int> overflowSink = null)
        {
            line = null;
            oversized = false;
            _line.Clear();
            var readAnything = false;

            while (true)
            {
                if (_position >= _length)
                {
                    _length = _reader.Read(_buffer, 0, _buffer.Length);
                    _position = 0;
                    if (_length <= 0)
                    {
                        _length = 0;
                        if (!readAnything)
                            return false;
                        break; // poslední řádek bez '\n'
                    }
                }

                readAnything = true;
                var newLine = Array.IndexOf(_buffer, '\n', _position, _length - _position);
                var end = newLine < 0 ? _length : newLine;
                var count = end - _position;

                if (!oversized && (long)_line.Length + count > _maxChars)
                {
                    oversized = true;
                    if (overflowSink != null && _line.Length > 0)
                    {
                        var collected = _line.ToString().ToCharArray();
                        overflowSink(collected, 0, collected.Length);
                    }
                    _line.Clear();
                }

                if (oversized)
                    overflowSink?.Invoke(_buffer, _position, count);
                else
                    _line.Append(_buffer, _position, count);

                if (newLine >= 0)
                {
                    _position = newLine + 1;
                    break;
                }
                _position = _length;
            }

            if (!oversized)
            {
                if (_line.Length > 0 && _line[_line.Length - 1] == '\r')
                    _line.Length--;
                line = _line.ToString();
            }
            return true;
        }
    }
}
