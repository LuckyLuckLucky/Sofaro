using Godot;
using System.Diagnostics;
using Sofaro.Core;

namespace Sofaro.Shell;

internal static class HeldButtons
{
    // Reads what is held. Buttons.On decides what it means on the current screen. Pressed: what went down since the last picture, one bit
    // for each JoyButton. It counts as held for this one picture, also when it is up again already.
    internal static Buttons Read(bool keyboard, bool slow, PadPlan plan, uint pressed)
    {
        bool Went(JoyButton button) => (pressed & ButtonBits.Of((int)button)) != 0;
        bool Down(Key key) => keyboard && Input.IsKeyPressed(key);
        bool left = Down(Key.Left), right = Down(Key.Right), up = Down(Key.Up), down = Down(Key.Down);
        bool accept = Down(Key.Enter) || Down(Key.KpEnter), back = Down(Key.Escape);
        bool start = Down(Key.Tab), search = Down(Key.F3), info = Down(Key.F2), delete = Down(Key.Delete), stick = Down(Key.F6);
        int shoulder = Down(Key.Pageup) ? -1 : Down(Key.Pagedown) ? 1 : 0, trigger = 0;
        bool held = left || right || up || down || accept || back || start || search || info || delete || stick || Down(Key.F4) || shoulder != 0;
        // Slow-start decisions require a controller.
        if (slow) left = right = up = down = accept = back = false;
        JoyButton detailsKey = Of(plan.Details), searchKey = Of(plan.Search), pictureKey = Of(plan.Picture);
        bool west = false, north = false, view = Down(Key.F4);
        foreach (var id in Input.GetConnectedJoypads())
        {
            for (var key = JoyButton.A; key < JoyButton.Max; key++)
                held |= Input.IsJoyButtonPressed(id, key);
            for (var axis = JoyAxis.LeftX; axis <= JoyAxis.TriggerRight; axis++)
                held |= Math.Abs(Input.GetJoyAxis(id, axis)) > 0.5;
            var x = Input.GetJoyAxis(id, JoyAxis.LeftX);
            var y = Input.GetJoyAxis(id, JoyAxis.LeftY);
            left |= Input.IsJoyButtonPressed(id, JoyButton.DpadLeft) || x < -0.5;
            right |= Input.IsJoyButtonPressed(id, JoyButton.DpadRight) || x > 0.5;
            up |= Input.IsJoyButtonPressed(id, JoyButton.DpadUp) || y < -0.5;
            down |= Input.IsJoyButtonPressed(id, JoyButton.DpadDown) || y > 0.5;
            if (Input.IsJoyButtonPressed(id, JoyButton.LeftShoulder)) shoulder = -1;
            if (Input.IsJoyButtonPressed(id, JoyButton.RightShoulder)) shoulder = 1;
            if (Input.GetJoyAxis(id, JoyAxis.TriggerLeft) > 0.5) trigger = -1;
            if (Input.GetJoyAxis(id, JoyAxis.TriggerRight) > 0.5) trigger = 1;
            accept |= Input.IsJoyButtonPressed(id, plan.Swap ? JoyButton.B : JoyButton.A);
            back |= Input.IsJoyButtonPressed(id, plan.Swap ? JoyButton.A : JoyButton.B);
            west |= Input.IsJoyButtonPressed(id, searchKey);
            north |= Input.IsJoyButtonPressed(id, detailsKey);
            view |= Input.IsJoyButtonPressed(id, JoyButton.Back);
            start |= Input.IsJoyButtonPressed(id, JoyButton.Start);
            stick |= Input.IsJoyButtonPressed(id, pictureKey);
        }
        held |= pressed != 0;
        left |= Went(JoyButton.DpadLeft);
        right |= Went(JoyButton.DpadRight);
        up |= Went(JoyButton.DpadUp);
        down |= Went(JoyButton.DpadDown);
        if (Went(JoyButton.LeftShoulder)) shoulder = -1;
        if (Went(JoyButton.RightShoulder)) shoulder = 1;
        accept |= Went(plan.Swap ? JoyButton.B : JoyButton.A);
        back |= Went(plan.Swap ? JoyButton.A : JoyButton.B);
        west |= Went(searchKey);
        north |= Went(detailsKey);
        view |= Went(JoyButton.Back);
        start |= Went(JoyButton.Start);
        stick |= Went(pictureKey);
        return new(!held, left ? -1 : right ? 1 : 0, up ? -1 : down ? 1 : 0, accept, back,
            shoulder, trigger, west, north, view, start, search, info, delete, stick);
    }

    private static JoyButton Of(PadKey key) => key switch { PadKey.X => JoyButton.X, PadKey.Y => JoyButton.Y, PadKey.LeftStick => JoyButton.LeftStick, _ => JoyButton.RightStick };

    // For the pointer in a web page, from all controllers together. Null: there is none.
    internal static PadHeld? Pad(bool swap)
    {
        var all = Input.GetConnectedJoypads();
        if (all.Count == 0) return null;
        double Most(JoyAxis axis) => all.Select(id => (double)Input.GetJoyAxis(id, axis)).MaxBy(Math.Abs);
        bool Down(JoyButton button) => all.Any(id => Input.IsJoyButtonPressed(id, button));
        return new(Most(JoyAxis.LeftX), Most(JoyAxis.LeftY), Most(JoyAxis.RightX), Most(JoyAxis.RightY), Down(swap ? JoyButton.B : JoyButton.A), Down(swap ? JoyButton.A : JoyButton.B), Down(JoyButton.X), Down(JoyButton.Y));
    }

    // Nothing is held but these buttons.
    internal static bool Only(uint buttons)
    {
        foreach (var id in Input.GetConnectedJoypads())
        {
            for (var key = JoyButton.A; key < JoyButton.Max; key++)
                if (Input.IsJoyButtonPressed(id, key) && (buttons & ButtonBits.Of((int)key)) == 0) return false;
            for (var axis = JoyAxis.LeftX; axis <= JoyAxis.TriggerRight; axis++)
                if (Math.Abs(Input.GetJoyAxis(id, axis)) > 0.5) return false;
        }
        return true;
    }

    // Which controller is in use decides about the hints.
    internal static void Used(Desk desk, int id, string control, float value)
    {
        if (!desk.Hints.WouldChange(id, control, value)) return;
        if (Math.Abs(value) > 0.5f) desk.LastPad = id; // Letting go of another one does not count.
        using var info = Input.GetJoyInfo(id);
        var vendor = info.TryGetValue("vendor_id", out var v) ? v.AsInt32() : 0;
        if (!desk.Hints.Change(id, control, value, vendor, info.ContainsKey("xinput_index")) || !desk.Probe) return;
        var product = info.TryGetValue("product_id", out var p) ? p.AsInt32() : 0;
        var name = Input.GetJoyName(id).Replace('\t', ' ').ReplaceLineEndings(" ");
        File.AppendAllText(Path.Combine(desk.Folder, "input.log"), FormattableString.Invariant(
            $"{Stopwatch.GetTimestamp()}\t{id}\t{name}\t{vendor}\t{product}\t{control}\t{value}\n"));
    }

    // What "Set up" writes into the emulators: the controller that was used last. Of two from Sony it is the one in the hand, and the first one only
    // when that one is gone.
    internal static SetupPad ForSetup(Desk desk)
    {
        if (desk.Hints.Current == Hint.PlayStation)
            foreach (var id in Input.GetConnectedJoypads().OrderBy(id => id == desk.LastPad ? 0 : 1))
            {
                using var info = Input.GetJoyInfo(id);
                if (SetupPads.Of(info.TryGetValue("vendor_id", out var v) ? v.AsInt32() : 0, info.TryGetValue("product_id", out var p) ? p.AsInt32() : 0) is not SetupPad.Xbox and var pad) return pad;
            }
        return SetupPad.Xbox;
    }

    // Releases can have been missed before. What is held now counts only after its release, so a third
    // button that is still down keeps the shortcut from firing.
    internal static void Again(HoldShortcut shortcut, long now)
    {
        shortcut.Reset();
        foreach (var id in Input.GetConnectedJoypads())
            for (var button = JoyButton.A; button < JoyButton.SdlMax; button++)
                if (Input.IsJoyButtonPressed(id, button)) shortcut.Button(id, button.ToString(), true, now);
    }
}
