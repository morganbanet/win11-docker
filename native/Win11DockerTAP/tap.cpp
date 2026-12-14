// Win11 Docker taskbar appearance component.
//
// Loaded into explorer.exe through the public XAML Diagnostics API (InitializeXamlDiagnosticsEx),
// it watches the taskbar's XAML tree and, on request from Win11 Docker, replaces the brush of the
// taskbar background and hides its top line. Explorer's original brushes are kept, so "restore"
// puts everything back exactly as it was.
//
// Win11 Docker talks to it with WM_COPYDATA messages sent to a message-only window this component
// creates (class name kWindowClass below). See Command.
//
// Rules for code in here: it runs inside Explorer, so nothing may throw out of a callback, nothing
// may block a UI thread for long, XAML objects are only touched on their own thread, and every
// failure is swallowed (and logged).

#include <windows.h>
#include <ocidl.h>
#include <xamlOM.h>
#undef GetCurrentTime // a Windows macro that collides with a WinRT method name

#include <algorithm>
#include <winrt/base.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.System.h>
#include <winrt/Windows.UI.h>
#include <winrt/Windows.UI.Xaml.h>
#include <winrt/Windows.UI.Xaml.Media.h>
#include <winrt/Windows.UI.Xaml.Media.Imaging.h>
#include <winrt/Windows.UI.Xaml.Shapes.h>
#include <winrt/Windows.Storage.Streams.h>

#include <cstdio>
#include <map>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

using namespace winrt;
namespace wux = winrt::Windows::UI::Xaml;
namespace wuxm = winrt::Windows::UI::Xaml::Media;
namespace wuxs = winrt::Windows::UI::Xaml::Shapes;
using winrt::Windows::System::DispatcherQueue;

EXTERN_C IMAGE_DOS_HEADER __ImageBase; // this module's base address, from the linker

// {8FFD3A79-D250-41C6-94CE-88F2FFCF949E}
static const CLSID CLSID_Win11DockerTap = {0x8ffd3a79, 0xd250, 0x41c6, {0x94, 0xce, 0x88, 0xf2, 0xff, 0xcf, 0x94, 0x9e}};

// Versioned, so an older copy still loaded in Explorer is never mistaken for this one.
static const wchar_t kWindowClass[] = L"Win11Docker.TAP.v2";
static const ULONG_PTR kCommandTag = 0x57444B31; // 'WDK1'

// ---- the command Win11 Docker sends (keep in step with Taskbar/AppearanceClient.cs) ----

enum class Op : uint32_t { Apply = 1, Restore = 2, Dump = 3 };
// Image: a picture prepared by Win11 Docker (the blurred wallpaper behind the taskbar), read from
// Command::path. File format: int32 width, int32 height, then width*height BGRA pixels.
enum class Fill : uint32_t { Original = 0, Solid = 1, Acrylic = 2, Image = 3 };

#pragma pack(push, 4)
struct Command
{
    uint32_t version;   // 1
    Op op;
    Fill fill;
    uint32_t argb;      // colour for Solid, tint for Acrylic: 0xAARRGGBB
    uint32_t hideLine;  // 1 = hide the taskbar's top line
    wchar_t path[260];  // Dump: file to write; Image: picture to show
};
#pragma pack(pop)

// ---- logging (to %LOCALAPPDATA%\Win11Docker\tap.log) ----

static std::mutex g_logLock;

static void Log(const wchar_t* format, ...)
{
    wchar_t dir[MAX_PATH];
    if (!GetEnvironmentVariableW(L"LOCALAPPDATA", dir, MAX_PATH)) return;
    std::wstring path = std::wstring(dir) + L"\\Win11Docker";
    CreateDirectoryW(path.c_str(), nullptr);
    path += L"\\tap.log";

    wchar_t line[1024];
    va_list args;
    va_start(args, format);
    _vsnwprintf_s(line, _TRUNCATE, format, args);
    va_end(args);

    SYSTEMTIME t;
    GetLocalTime(&t);
    std::lock_guard lock(g_logLock);
    FILE* f = nullptr;
    if (_wfopen_s(&f, path.c_str(), L"a, ccs=UTF-8") == 0 && f)
    {
        fwprintf(f, L"%02d:%02d:%02d.%03d [%lu] %s\n", t.wHour, t.wMinute, t.wSecond, t.wMilliseconds,
                 GetCurrentThreadId(), line);
        fclose(f);
    }
}

// ---- state ----

struct Node
{
    InstanceHandle parent = 0;
    std::wstring type;
    std::wstring name;
};

// What the taskbar should look like (set by commands, read on the UI threads).
struct Look
{
    bool active = false;          // false = Explorer's own look
    Fill fill = Fill::Original;
    uint32_t argb = 0;
    bool hideLine = false;
    std::wstring image;           // Fill::Image: picture file
};

// One element this component changes. Only touched on its own UI thread (queue).
struct Target
{
    InstanceHandle handle = 0;
    bool line = false;            // the thin top line rather than the fill
    DispatcherQueue queue{nullptr};
    wuxs::Shape shape{nullptr};
    bool saved = false;
    wuxm::Brush originalFill{nullptr};
    wux::Visibility originalVisibility = wux::Visibility::Visible;
    wuxm::Brush ourFill{nullptr}; // the brush we set, to tell our changes from Explorer's
    int64_t fillToken = 0;
    bool applying = false;
};

class Tap;
static Tap* g_tap = nullptr; // the live instance in this Explorer

class Tap : public implements<Tap, IObjectWithSite, IVisualTreeServiceCallback2>
{
public:
    // ---- IObjectWithSite ----

    HRESULT STDMETHODCALLTYPE SetSite(IUnknown* site) noexcept override
    {
        try
        {
            if (!site)
            {
                m_diagnostics = nullptr;
                return S_OK;
            }
            m_diagnostics = nullptr;
            check_hresult(site->QueryInterface(IID_PPV_ARGS(m_diagnostics.put())));
            g_tap = this;
            Log(L"site set");

            // AdviseVisualTreeChange replays the existing tree through OnVisualTreeChange on the
            // UI threads and waits for that, so it must not be called from one of them.
            com_ptr<Tap> self;
            self.copy_from(this);
            std::thread([self]
            {
                try
                {
                    auto service = self->m_diagnostics.as<IVisualTreeService3>();
                    HRESULT hr = service->AdviseVisualTreeChange(self.get());
                    Log(L"advise: 0x%08X", hr);
                }
                catch (...)
                {
                    Log(L"advise failed: 0x%08X", to_hresult());
                }
            }).detach();
            return S_OK;
        }
        catch (...)
        {
            Log(L"SetSite failed: 0x%08X", to_hresult());
            return S_OK; // never fail into Explorer
        }
    }

    HRESULT STDMETHODCALLTYPE GetSite(REFIID riid, void** site) noexcept override
    {
        if (!m_diagnostics) { *site = nullptr; return E_FAIL; }
        return m_diagnostics->QueryInterface(riid, site);
    }

    // ---- IVisualTreeServiceCallback(2): called on the UI thread that owns the element ----

    HRESULT STDMETHODCALLTYPE OnVisualTreeChange(ParentChildRelation relation, VisualElement element,
                                                 VisualMutationType mutation) noexcept override
    {
        try
        {
            EnsureWindow();

            std::wstring type = element.Type ? element.Type : L"";
            std::wstring name = element.Name ? element.Name : L"";

            if (mutation == Add)
            {
                {
                    std::lock_guard lock(m_lock);
                    m_nodes[element.Handle] = Node{relation.Parent, type, name};
                }
                bool isRect = type == L"Windows.UI.Xaml.Shapes.Rectangle";
                bool fill = isRect && name == L"BackgroundFill";
                bool line = isRect && name == L"BackgroundStroke";
                if ((fill || line) && UnderTaskbarBackground(relation.Parent))
                {
                    auto target = std::make_shared<Target>();
                    target->handle = element.Handle;
                    target->line = line;
                    target->queue = DispatcherQueue::GetForCurrentThread();
                    target->shape = ShapeOf(element.Handle);
                    if (target->shape && target->queue)
                    {
                        Look look;
                        {
                            std::lock_guard lock(m_lock);
                            m_targets.push_back(target);
                            look = m_look;
                        }
                        Log(L"found %s (%llu)", name.c_str(), element.Handle);
                        if (look.active) ApplyTo(target, look);
                    }
                }
            }
            else
            {
                std::lock_guard lock(m_lock);
                m_nodes.erase(element.Handle);
                std::erase_if(m_targets, [&](const auto& t) { return t->handle == element.Handle; });
            }
        }
        catch (...)
        {
            Log(L"tree change failed: 0x%08X", to_hresult());
        }
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE OnElementStateChanged(InstanceHandle, VisualElementState, LPCWSTR) noexcept override
    {
        return S_OK;
    }

    // ---- commands (any thread: the work is queued onto each target's UI thread) ----

    void Handle(const Command& c)
    {
        try
        {
            if (c.op == Op::Dump)
            {
                Dump(c.path);
                return;
            }

            Look look;
            std::vector<std::shared_ptr<Target>> targets;
            {
                std::lock_guard lock(m_lock);
                if (c.op == Op::Apply)
                {
                    m_look.active = true;
                    m_look.fill = c.fill;
                    m_look.argb = c.argb;
                    m_look.hideLine = c.hideLine != 0;
                    m_look.image = c.fill == Fill::Image ? std::wstring(c.path) : std::wstring();
                }
                else
                {
                    m_look.active = false;
                }
                look = m_look;
                targets = m_targets;
            }

            com_ptr<Tap> self;
            self.copy_from(this);
            for (auto& t : targets)
            {
                t->queue.TryEnqueue([self, t, look]
                {
                    if (look.active) self->ApplyTo(t, look);
                    else self->RestoreTo(*t);
                });
            }
        }
        catch (...)
        {
            Log(L"command %u failed: 0x%08X", static_cast<uint32_t>(c.op), to_hresult());
        }
    }

private:
    bool UnderTaskbarBackground(InstanceHandle handle)
    {
        std::lock_guard lock(m_lock);
        for (int depth = 0; handle && depth < 8; depth++)
        {
            auto it = m_nodes.find(handle);
            if (it == m_nodes.end()) return false;
            if (it->second.type == L"Taskbar.TaskbarBackground") return true;
            handle = it->second.parent;
        }
        return false;
    }

    wuxs::Shape ShapeOf(InstanceHandle handle)
    {
        com_ptr<::IInspectable> object;
        if (!m_diagnostics || FAILED(m_diagnostics->GetIInspectableFromHandle(handle, object.put())) || !object)
            return nullptr;
        return object.try_as<wuxs::Shape>();
    }

    static winrt::Windows::UI::Color ColorOf(uint32_t argb)
    {
        return {static_cast<uint8_t>(argb >> 24), static_cast<uint8_t>(argb >> 16),
                static_cast<uint8_t>(argb >> 8), static_cast<uint8_t>(argb)};
    }

    // Reads a picture written by Win11 Docker into a XAML bitmap (on the UI thread).
    static wuxm::Brush MakeImageBrush(const std::wstring& path)
    {
        FILE* f = nullptr;
        if (_wfopen_s(&f, path.c_str(), L"rb") != 0 || !f) return nullptr;
        int32_t size[2]{};
        wuxm::Brush result{nullptr};
        if (fread(size, sizeof(int32_t), 2, f) == 2 && size[0] > 0 && size[1] > 0 && size[0] <= 16384 && size[1] <= 1024)
        {
            wuxm::Imaging::WriteableBitmap bitmap(size[0], size[1]);
            auto buffer = bitmap.PixelBuffer();
            size_t bytes = static_cast<size_t>(size[0]) * size[1] * 4;
            if (buffer.Capacity() >= bytes && fread(buffer.data(), 1, bytes, f) == bytes)
            {
                buffer.Length(static_cast<uint32_t>(bytes));
                bitmap.Invalidate();
                wuxm::ImageBrush brush;
                brush.ImageSource(bitmap);
                brush.Stretch(wuxm::Stretch::Fill);
                result = brush;
            }
        }
        fclose(f);
        return result;
    }

    static wuxm::Brush MakeBrush(const Look& look)
    {
        if (look.fill == Fill::Image)
        {
            auto brush = MakeImageBrush(look.image);
            if (brush) return brush;
            Log(L"could not read picture %s", look.image.c_str());
            return wuxm::SolidColorBrush(ColorOf(look.argb)); // the tint colour stands in
        }
        auto colour = ColorOf(look.argb);
        if (look.fill == Fill::Acrylic)
        {
            wuxm::AcrylicBrush brush;
            brush.BackgroundSource(wuxm::AcrylicBackgroundSource::HostBackdrop);
            brush.TintColor({255, colour.R, colour.G, colour.B});
            brush.TintOpacity(colour.A / 255.0);
            brush.FallbackColor(colour);
            return brush;
        }
        return wuxm::SolidColorBrush(colour);
    }

    // On the target's UI thread.
    void ApplyTo(const std::shared_ptr<Target>& target, const Look& look)
    {
        Target& t = *target;
        try
        {
            auto& shape = t.shape;
            if (!t.saved)
            {
                t.originalFill = shape.Fill();
                t.originalVisibility = shape.Visibility();
                t.saved = true;

                // Explorer swaps the brush itself at times (for example when Start opens); put
                // ours back whenever that happens while a look is active.
                if (!t.line)
                {
                    com_ptr<Tap> self;
                    self.copy_from(this);
                    std::weak_ptr<Target> weak = target; // the element may go away before Explorer calls back
                    t.fillToken = shape.RegisterPropertyChangedCallback(wuxs::Shape::FillProperty(),
                        [self, weak](const wux::DependencyObject&, const wux::DependencyProperty&)
                        {
                            if (auto alive = weak.lock()) self->OnFillChanged(alive);
                        });
                }
            }

            t.applying = true;
            if (t.line)
            {
                shape.Visibility(look.hideLine ? wux::Visibility::Collapsed : t.originalVisibility);
            }
            else if (look.fill == Fill::Original)
            {
                t.ourFill = nullptr;
                shape.Fill(t.originalFill);
            }
            else
            {
                t.ourFill = MakeBrush(look);
                shape.Fill(t.ourFill);
            }
            t.applying = false;
        }
        catch (...)
        {
            t.applying = false;
            Log(L"apply failed: 0x%08X", to_hresult());
        }
    }

    // On the target's UI thread.
    void OnFillChanged(const std::shared_ptr<Target>& target)
    {
        Target& t = *target;
        try
        {
            if (t.applying) return;
            Look look;
            {
                std::lock_guard lock(m_lock);
                look = m_look;
            }
            if (!look.active || look.fill == Fill::Original) return;
            // Explorer set a new brush of its own: remember it as the original, then re-apply.
            auto current = t.shape.Fill();
            if (current == t.ourFill) return;
            t.originalFill = current;
            ApplyTo(target, look);
        }
        catch (...)
        {
            Log(L"re-apply failed: 0x%08X", to_hresult());
        }
    }

    // On the target's UI thread.
    void RestoreTo(Target& t)
    {
        try
        {
            if (!t.saved) return;
            t.applying = true;
            t.shape.Fill(t.originalFill);
            t.shape.Visibility(t.originalVisibility);
            t.ourFill = nullptr;
            t.applying = false;
        }
        catch (...)
        {
            t.applying = false;
            Log(L"restore failed: 0x%08X", to_hresult());
        }
    }

    void Dump(const wchar_t* path)
    {
        std::lock_guard lock(m_lock);
        FILE* f = nullptr;
        if (_wfopen_s(&f, path, L"w, ccs=UTF-8") != 0 || !f) return;
        for (auto& [handle, node] : m_nodes)
            fwprintf(f, L"%llu\t%llu\t%s\t%s\n", handle, node.parent, node.type.c_str(), node.name.c_str());
        fclose(f);
        Log(L"dumped %zu elements, %zu targets", m_nodes.size(), m_targets.size());
    }

    void EnsureWindow();

    com_ptr<IXamlDiagnostics> m_diagnostics;
    std::mutex m_lock;                                // guards m_nodes, m_targets, m_look
    std::map<InstanceHandle, Node> m_nodes;
    std::vector<std::shared_ptr<Target>> m_targets;
    Look m_look;
    HWND m_window = nullptr;
};

static LRESULT CALLBACK WindowProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam)
{
    if (msg == WM_COPYDATA && g_tap)
    {
        auto data = reinterpret_cast<const COPYDATASTRUCT*>(lParam);
        if (data && data->dwData == kCommandTag && data->lpData && data->cbData >= offsetof(Command, path))
        {
            Command c{};
            memcpy(&c, data->lpData, std::min(static_cast<size_t>(data->cbData), sizeof(Command)));
            c.path[259] = 0;
            if (c.version == 1) g_tap->Handle(c);
            return TRUE;
        }
    }
    return DefWindowProcW(hwnd, msg, wParam, lParam);
}

void Tap::EnsureWindow()
{
    if (m_window) return;
    WNDCLASSW wc{};
    wc.lpfnWndProc = WindowProc;
    wc.hInstance = reinterpret_cast<HINSTANCE>(&__ImageBase);
    wc.lpszClassName = kWindowClass;
    RegisterClassW(&wc); // fails harmlessly if already registered
    m_window = CreateWindowExW(0, kWindowClass, kWindowClass, 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, wc.hInstance, nullptr);
    // Let Win11 Docker reach us even if Explorer filters window messages.
    if (m_window) ChangeWindowMessageFilterEx(m_window, WM_COPYDATA, MSGFLT_ALLOW, nullptr);
    Log(L"command window %p created", m_window);
}

// ---- COM plumbing ----

struct Factory : implements<Factory, IClassFactory>
{
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer, REFIID riid, void** result) noexcept override
    {
        *result = nullptr;
        if (outer) return CLASS_E_NOAGGREGATION;
        try
        {
            return make<Tap>().as<IUnknown>()->QueryInterface(riid, result);
        }
        catch (...)
        {
            return to_hresult();
        }
    }

    HRESULT STDMETHODCALLTYPE LockServer(BOOL) noexcept override { return S_OK; }
};

extern "C" HRESULT __stdcall DllGetClassObject(REFCLSID clsid, REFIID riid, void** result)
{
    *result = nullptr;
    if (clsid != CLSID_Win11DockerTap) return CLASS_E_CLASSNOTAVAILABLE;
    try
    {
        return make<Factory>().as<IUnknown>()->QueryInterface(riid, result);
    }
    catch (...)
    {
        return to_hresult();
    }
}

// Never unload: XAML may still hold brushes and callbacks that point into this module.
extern "C" HRESULT __stdcall DllCanUnloadNow() { return S_FALSE; }

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH) DisableThreadLibraryCalls(module);
    return TRUE;
}
