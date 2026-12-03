using System.Runtime.InteropServices;

namespace DictaKey.Native;

// Minimal, hand-written COM bindings for Windows UI Automation (UIAutomationClient.h).
// Methods are called through their vtable slot numbers (verified against the Windows SDK header),
// which keeps this Native AOT compatible without any COM marshalling.

[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct VARIANT
{
    public const ushort VT_I4 = 3;
    public const ushort VT_BOOL = 11;

    [FieldOffset(0)] public ushort vt;
    [FieldOffset(8)] public int intVal;
    [FieldOffset(8)] public short boolVal;

    public static VARIANT FromInt(int value) => new() { vt = VT_I4, intVal = value };

    public static VARIANT FromBool(bool value) => new() { vt = VT_BOOL, boolVal = (short)(value ? -1 : 0) };
}

internal static unsafe partial class Ole
{
    public const uint COINIT_MULTITHREADED = 0x0;
    public const uint CLSCTX_INPROC_SERVER = 0x1;

    [LibraryImport("ole32.dll")]
    public static partial int CoInitializeEx(nint pvReserved, uint dwCoInit);

    [LibraryImport("ole32.dll")]
    public static partial int CoCreateInstance(in Guid rclsid, nint pUnkOuter, uint dwClsContext, in Guid riid, out nint ppv);

    [LibraryImport("oleaut32.dll")]
    public static partial void SysFreeString(nint bstr);

    [LibraryImport("oleaut32.dll")]
    public static partial uint SysStringLen(nint bstr);

    public static void** Vtbl(nint comObject) => *(void***)comObject;

    public static void Release(nint comObject)
    {
        if (comObject != 0)
        {
            ((delegate* unmanaged<nint, uint>)Vtbl(comObject)[2])(comObject);
        }
    }

    /// <summary>Copies a BSTR into a managed string and frees it.</summary>
    public static string TakeBstr(nint bstr)
    {
        if (bstr == 0)
        {
            return string.Empty;
        }

        try
        {
            return new string((char*)bstr, 0, (int)SysStringLen(bstr));
        }
        finally
        {
            SysFreeString(bstr);
        }
    }
}

internal static unsafe class Uia
{
    public static readonly Guid CLSID_CUIAutomation = new("ff48dba4-60ef-4201-aa87-54103eef594e");
    public static readonly Guid IID_IUIAutomation = new("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee");
    public static readonly Guid IID_IUIAutomationTogglePattern = new("94cf8058-9b8d-4ab9-8bfd-4cd0a33c8c70");
    public static readonly Guid IID_IUIAutomationValuePattern = new("a94cd8b1-0844-4cd6-9d2d-640537ab39e9");

    public const int TreeScope_Descendants = 0x4;

    public const int UIA_ControlTypePropertyId = 30003;
    public const int UIA_IsTogglePatternAvailablePropertyId = 30041;
    public const int UIA_IsValuePatternAvailablePropertyId = 30043;

    public const int UIA_ButtonControlTypeId = 50000;
    public const int UIA_EditControlTypeId = 50004;

    public const int UIA_ValuePatternId = 10002;
    public const int UIA_TogglePatternId = 10015;

    public const int ToggleState_On = 1;

    // ---- IUIAutomation ----

    public static int ElementFromHandle(nint uia, nint hwnd, out nint element)
    {
        nint result = 0;
        int hr = ((delegate* unmanaged<nint, nint, nint*, int>)Ole.Vtbl(uia)[6])(uia, hwnd, &result);
        element = result;
        return hr;
    }

    public static int CreatePropertyCondition(nint uia, int propertyId, VARIANT value, out nint condition)
    {
        nint result = 0;
        int hr = ((delegate* unmanaged<nint, int, VARIANT, nint*, int>)Ole.Vtbl(uia)[23])(uia, propertyId, value, &result);
        condition = result;
        return hr;
    }

    public static int CreateAndCondition(nint uia, nint condition1, nint condition2, out nint condition)
    {
        nint result = 0;
        int hr = ((delegate* unmanaged<nint, nint, nint, nint*, int>)Ole.Vtbl(uia)[25])(uia, condition1, condition2, &result);
        condition = result;
        return hr;
    }

    // ---- IUIAutomationElement ----

    public static int SetFocus(nint element) =>
        ((delegate* unmanaged<nint, int>)Ole.Vtbl(element)[3])(element);

    public static int FindAll(nint element, int scope, nint condition, out nint elementArray)
    {
        nint result = 0;
        int hr = ((delegate* unmanaged<nint, int, nint, nint*, int>)Ole.Vtbl(element)[6])(element, scope, condition, &result);
        elementArray = result;
        return hr;
    }

    public static int GetCurrentPatternAs(nint element, int patternId, Guid iid, out nint pattern)
    {
        nint result = 0;
        int hr = ((delegate* unmanaged<nint, int, Guid*, nint*, int>)Ole.Vtbl(element)[14])(element, patternId, &iid, &result);
        pattern = result;
        return hr;
    }

    public static string GetName(nint element) => GetBstr(element, 23);

    public static string GetAutomationId(nint element) => GetBstr(element, 29);

    public static bool HasKeyboardFocus(nint element) => GetBool(element, 26);

    public static bool IsEnabled(nint element) => GetBool(element, 28);

    // ---- IUIAutomationElementArray ----

    public static int GetLength(nint elementArray)
    {
        int length = 0;
        int hr = ((delegate* unmanaged<nint, int*, int>)Ole.Vtbl(elementArray)[3])(elementArray, &length);
        return hr < 0 ? 0 : length;
    }

    public static nint GetElement(nint elementArray, int index)
    {
        nint result = 0;
        int hr = ((delegate* unmanaged<nint, int, nint*, int>)Ole.Vtbl(elementArray)[4])(elementArray, index, &result);
        return hr < 0 ? 0 : result;
    }

    // ---- Patterns ----

    /// <summary>IUIAutomationTogglePattern::get_CurrentToggleState</summary>
    public static int GetToggleState(nint togglePattern)
    {
        int state = 0;
        int hr = ((delegate* unmanaged<nint, int*, int>)Ole.Vtbl(togglePattern)[4])(togglePattern, &state);
        return hr < 0 ? -1 : state;
    }

    /// <summary>IUIAutomationValuePattern::get_CurrentValue</summary>
    public static string? GetValue(nint valuePattern)
    {
        nint bstr = 0;
        int hr = ((delegate* unmanaged<nint, nint*, int>)Ole.Vtbl(valuePattern)[4])(valuePattern, &bstr);
        return hr < 0 ? null : Ole.TakeBstr(bstr);
    }

    private static string GetBstr(nint element, int slot)
    {
        nint bstr = 0;
        int hr = ((delegate* unmanaged<nint, nint*, int>)Ole.Vtbl(element)[slot])(element, &bstr);
        return hr < 0 ? string.Empty : Ole.TakeBstr(bstr);
    }

    private static bool GetBool(nint element, int slot)
    {
        int value = 0;
        int hr = ((delegate* unmanaged<nint, int*, int>)Ole.Vtbl(element)[slot])(element, &value);
        return hr >= 0 && value != 0;
    }
}
