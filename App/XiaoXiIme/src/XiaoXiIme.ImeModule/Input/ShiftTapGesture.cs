namespace XiaoXiIme.ImeModule;

internal struct ShiftTapGesture
{
    private nint _context;
    private ushort _key;

    internal bool Observe(nint context, ushort key, bool isKeyUp, bool isRepeat, uint modifiers, bool capsLock)
    {
        const uint shortcutModifiers = ImeKeyTranslator.ControlModifier | ImeKeyTranslator.AltModifier |
            ImeKeyTranslator.MetaModifier;
        if (context == 0 || capsLock || (modifiers & shortcutModifiers) != 0 ||
            key is not (0x10 or 0xA0 or 0xA1))
        {
            Reset();
            return false;
        }

        if (isKeyUp)
        {
            var tapped = _context == context && _key == key && (modifiers & ImeKeyTranslator.ShiftModifier) == 0;
            Reset();
            return tapped;
        }

        if (!isRepeat)
        {
            if (_context != 0)
            {
                Reset();
            }
            else
            {
                _context = context;
                _key = key;
            }
        }
        return false;
    }

    internal void Reset() => this = default;
}
