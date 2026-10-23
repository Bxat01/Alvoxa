using System;

namespace Alvoxa
{
    /// <summary>
    /// An error the engine reported. <see cref="Message"/> is written for the
    /// person reading it, so the interface can show it as-is.
    /// </summary>
    public sealed class EngineException : Exception
    {
        public readonly string Code;

        public EngineException(string code, string message)
            : base(message)
        {
            Code = code;
        }
    }
}
