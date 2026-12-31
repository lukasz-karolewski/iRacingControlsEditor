using ControlsEditor.Core;
using SharpGen.Runtime;
using Vortice.DirectInput;

namespace ControlsEditor;

public sealed record InputDevice(Guid Instance, Guid Product, string Name);

/// <summary>Reads game controllers through DirectInput, which is where iRacing's device GUIDs come from.</summary>
public sealed class InputDevices : IDisposable
{
    sealed class Open
    {
        public required InputDevice Info;
        public required IDirectInputDevice8 Device;
        public int[] AxisNumbers = [];
        public int[]? StartAxes;
        public bool[] Buttons = [];
        public int Hat = -1;
        public bool Settled;
    }

    readonly List<Open> open = [];
    readonly IDirectInput8 input = DInput.DirectInput8Create();
    DateTime opened = DateTime.UtcNow;
    DateTime lastHit;
    Guid lastDevice;

    public static IReadOnlyList<InputDevice> List()
    {
        using var input = DInput.DirectInput8Create();
        return Enumerate(input);
    }

    static List<InputDevice> Enumerate(IDirectInput8 input) =>
        [.. input.GetDevices(DeviceClass.GameControl, DeviceEnumerationFlags.AttachedOnly)
            .Select(d => new InputDevice(d.InstanceGuid, d.ProductGuid, d.InstanceName))];

    public InputDevices(IntPtr window)
    {
        foreach (var info in Enumerate(input))
        {
            IDirectInputDevice8? device = null;
            try
            {
                device = input.CreateDevice(info.Instance);
                device.SetDataFormat<RawJoystickState>().CheckError();
                device.SetCooperativeLevel(window, CooperativeLevel.Background | CooperativeLevel.NonExclusive).CheckError();
                open.Add(new() { Info = info, Device = device, AxisNumbers = ReadAxisNumbers(device) });
            }
            catch (SharpGenException) { device?.Dispose(); } // unplugged or unavailable
        }
    }

    public int Count => open.Count;

    /// <summary>
    /// iRacing numbers axes by DirectInput object instance (joyCalib.yaml lists a G27's pedals as 2 and 3),
    /// not by position in the joystick state. Offsets 0-28 are X, Y, Z, Rx, Ry, Rz and two sliders.
    /// </summary>
    static int[] ReadAxisNumbers(IDirectInputDevice8 device)
    {
        var numbers = new int[8];
        for (int i = 0; i < 8; i++)
        {
            try { numbers[i] = device.GetObjectInfoByOffset(i * 4).ObjectId.InstanceNumber; }
            catch (SharpGenException) { numbers[i] = -1; }
        }
        return numbers;
    }

    /// <summary>Forget earlier readings, after a pause in polling.</summary>
    public void Restart()
    {
        foreach (var d in open) (d.StartAxes, d.Settled) = (null, false);
        opened = DateTime.UtcNow;
    }

    /// <summary>The input that was just pressed or moved, or null. Call repeatedly.</summary>
    public Binding? Poll(bool allowAxis, bool allowButton)
    {
        Binding? hit = null;
        foreach (var d in open)
        {
            JoystickState s;
            try
            {
                if (d.Device.Poll().Failure)
                {
                    if (d.Device.Acquire().Failure) continue;
                    d.Device.Poll();
                }
                s = d.Device.GetCurrentJoystickState();
            }
            catch (SharpGenException) { continue; }

            int[] axes = [s.X, s.Y, s.Z, s.RotationX, s.RotationY, s.RotationZ, s.Sliders[0], s.Sliders[1]];
            int hat = s.PointOfViewControllers[0];
            // Devices can read as all zeros until their first report, which then looks like many inputs at once.
            // Take that as the resting state, not as something the user pressed.
            if (d.StartAxes is { } start && !d.Settled)
            {
                int changed = Enumerable.Range(0, 8).Count(i => Math.Abs(axes[i] - start[i]) > 1000)
                    + s.Buttons.Where((b, i) => b != d.Buttons[i]).Count() + (hat != d.Hat ? 1 : 0);
                if (changed > 1) d.StartAxes = null;
                d.Settled = changed > 0;
            }
            if (d.StartAxes is null || DateTime.UtcNow - opened < TimeSpan.FromMilliseconds(400))
            {
                (d.StartAxes, d.Buttons, d.Hat) = (axes, (bool[])s.Buttons.Clone(), hat);
                continue;
            }
            Binding? found = null;
            if (allowButton)
            {
                // iRacing's encoding of buttons above 63 and of extra hats is not known, so they are not offered.
                for (int i = 0; i < Math.Min(64, s.Buttons.Length) && found is null; i++)
                    if (s.Buttons[i] && !d.Buttons[i]) found = Binding.ForButton(d.Info.Instance, d.Info.Product, i);
                if (found is null && hat != d.Hat && hat is 0 or 9000 or 18000 or 27000)
                    found = Binding.ForButton(d.Info.Instance, d.Info.Product, Binding.HatBase + hat / 9000);
            }
            if (allowAxis && found is null)
                for (int i = 0; i < 8 && found is null; i++)
                    if (d.AxisNumbers[i] >= 0 && Math.Abs(axes[i] - d.StartAxes[i]) > 65535 / 4)
                    {
                        found = Binding.ForAxis(d.Info.Instance, d.Info.Product, d.AxisNumbers[i], axes[i] > d.StartAxes[i]);
                        d.StartAxes = axes;
                    }
            (d.Buttons, d.Hat) = ((bool[])s.Buttons.Clone(), hat);

            // Some wheels show up as several devices; ignore echoes of the same press on another one.
            if (found is null || hit is not null || d.Info.Instance != lastDevice && DateTime.UtcNow - lastHit < TimeSpan.FromMilliseconds(300)) continue;
            (hit, lastHit, lastDevice) = (found, DateTime.UtcNow, d.Info.Instance);
        }
        return hit;
    }

    public void Dispose()
    {
        foreach (var d in open) { d.Device.Unacquire(); d.Device.Dispose(); }
        open.Clear();
        input.Dispose();
    }
}
