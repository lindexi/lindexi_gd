namespace XiaoXiIme.ImeModule.Tests;

public class ShiftTapGestureTests
{
    [Theory]
    [InlineData(0x10)]
    [InlineData(0xA0)]
    [InlineData(0xA1)]
    public void WhenShiftIsTappedThenOnlyReleaseTriggersToggle(ushort key)
    {
        var gesture = new ShiftTapGesture();
        var down = gesture.Observe(1, key, false, false, ImeKeyTranslator.ShiftModifier, false);
        var up = gesture.Observe(1, key, true, true, 0, false);
        var extraUp = gesture.Observe(1, key, true, true, 0, false);

        Assert.Equal((false, true, false), (down, up, extraUp));
    }

    [Theory]
    [InlineData(0x41)]
    [InlineData(0x11)]
    [InlineData(0xA1)]
    public void WhenAnotherKeyIsPressedThenShiftReleaseDoesNotToggle(ushort otherKey)
    {
        var gesture = new ShiftTapGesture();
        gesture.Observe(1, 0xA0, false, false, ImeKeyTranslator.ShiftModifier, false);
        gesture.Observe(1, otherKey, false, false, ImeKeyTranslator.ShiftModifier, false);

        Assert.False(gesture.Observe(1, 0xA0, true, true, 0, false));
    }

    [Fact]
    public void WhenInputContextChangesThenShiftReleaseDoesNotToggle()
    {
        var gesture = new ShiftTapGesture();
        gesture.Observe(1, 0x10, false, false, ImeKeyTranslator.ShiftModifier, false);

        Assert.False(gesture.Observe(2, 0x10, true, true, 0, false));
    }

    [Theory]
    [InlineData(ImeKeyTranslator.ControlModifier, false)]
    [InlineData(ImeKeyTranslator.AltModifier, false)]
    [InlineData(ImeKeyTranslator.MetaModifier, false)]
    [InlineData(0u, true)]
    public void WhenShiftStartsInShortcutOrCapsLockThenReleaseDoesNotToggle(uint modifiers, bool capsLock)
    {
        var gesture = new ShiftTapGesture();
        gesture.Observe(1, 0x10, false, false, modifiers, capsLock);

        Assert.False(gesture.Observe(1, 0x10, true, true, 0, false));
    }
}
