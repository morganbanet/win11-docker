using System.Runtime.InteropServices;

namespace Win11Docker.Native;

// Hand-declared UI Automation COM interfaces (UIAutomationClient.h). Only the methods this app
// calls have real signatures; the "_"-prefixed placeholders exist purely to keep the vtable order
// right and must never be called. Do not reorder or remove anything.

internal static class UiaIds
{
    public static readonly Guid CUIAutomation8 = new("e22ad333-b25f-460c-83d0-0581107395c9");

    public const int BoundingRectangle = 30001;
    public const int AutomationId = 30011;
    public const int ClassName = 30012;

    public const int TreeScopeSubtree = 7;
    public const int ElementModeFull = 1;

    public static IUIAutomation Create()
    {
        var type = Type.GetTypeFromCLSID(CUIAutomation8, throwOnError: true)!;
        return (IUIAutomation)Activator.CreateInstance(type)!;
    }
}

[ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationCondition
{
}

[ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomation
{
    void _CompareElements();                 // 0
    void _CompareRuntimeIds();               // 1
    void _GetRootElement();                  // 2
    [return: MarshalAs(UnmanagedType.Interface)]
    IUIAutomationElement ElementFromHandle(nint hwnd); // 3
    void _ElementFromPoint();                // 4
    void _GetFocusedElement();               // 5
    void _GetRootElementBuildCache();        // 6
    [return: MarshalAs(UnmanagedType.Interface)]
    IUIAutomationElement ElementFromHandleBuildCache(nint hwnd,
        [MarshalAs(UnmanagedType.Interface)] IUIAutomationCacheRequest cacheRequest); // 7
    void _ElementFromPointBuildCache();      // 8
    void _GetFocusedElementBuildCache();     // 9
    void _CreateTreeWalker();                // 10
    void _get_ControlViewWalker();           // 11
    void _get_ContentViewWalker();           // 12
    void _get_RawViewWalker();               // 13
    [return: MarshalAs(UnmanagedType.Interface)]
    IUIAutomationCondition get_RawViewCondition(); // 14
    [return: MarshalAs(UnmanagedType.Interface)]
    IUIAutomationCondition get_ControlViewCondition(); // 15
    void _get_ContentViewCondition();        // 16
    [return: MarshalAs(UnmanagedType.Interface)]
    IUIAutomationCacheRequest CreateCacheRequest(); // 17
}

[ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationElement
{
    void _SetFocus();                        // 0
    void _GetRuntimeId();                    // 1
    void _FindFirst();                       // 2
    void _FindAll();                         // 3
    void _FindFirstBuildCache();             // 4
    void _FindAllBuildCache();               // 5
    [return: MarshalAs(UnmanagedType.Interface)]
    IUIAutomationElement BuildUpdatedCache(
        [MarshalAs(UnmanagedType.Interface)] IUIAutomationCacheRequest cacheRequest); // 6
    [return: MarshalAs(UnmanagedType.Struct)]
    object? GetCurrentPropertyValue(int propertyId); // 7
    void _GetCurrentPropertyValueEx();       // 8
    [return: MarshalAs(UnmanagedType.Struct)]
    object? GetCachedPropertyValue(int propertyId); // 9
    void _GetCachedPropertyValueEx();        // 10
    void _GetCurrentPatternAs();             // 11
    void _GetCachedPatternAs();              // 12
    void _GetCurrentPattern();               // 13
    void _GetCachedPattern();                // 14
    void _GetCachedParent();                 // 15
    [return: MarshalAs(UnmanagedType.Interface)]
    IUIAutomationElementArray? GetCachedChildren(); // 16
}

[ComImport, Guid("b32a92b5-bc25-4078-9c08-d7ee95c48e03"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationCacheRequest
{
    void AddProperty(int propertyId);        // 0
    void _AddPattern();                      // 1
    void _Clone();                           // 2
    void _get_TreeScope();                   // 3
    void put_TreeScope(int scope);           // 4
    void _get_TreeFilter();                  // 5
    void put_TreeFilter([MarshalAs(UnmanagedType.Interface)] IUIAutomationCondition filter); // 6
    void _get_AutomationElementMode();       // 7
    void put_AutomationElementMode(int mode); // 8
}

[ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationElementArray
{
    int get_Length();                        // 0
    [return: MarshalAs(UnmanagedType.Interface)]
    IUIAutomationElement GetElement(int index); // 1
}
