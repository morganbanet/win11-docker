// Win11 Docker taskbar appearance component.
//
// Loaded into explorer.exe through the public XAML Diagnostics API (InitializeXamlDiagnosticsEx),
// it watches the taskbar's XAML tree and, on request from Win11 Docker, replaces the brush of the
// taskbar background, hides its top line and shows the app icons in black and white. Explorer's
// originals are kept, so "restore" puts everything back exactly as it was.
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
#include <windows.graphics.effects.interop.h>
#undef GetCurrentTime // a Windows macro that collides with a WinRT method name

#include <algorithm>
#include <winrt/base.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Graphics.Effects.h>
#include <winrt/Windows.System.h>
#include <winrt/Windows.UI.h>
#include <winrt/Windows.UI.Composition.h>
#include <winrt/Windows.UI.Xaml.h>
#include <winrt/Windows.UI.Xaml.Controls.h>
#include <winrt/Windows.UI.Xaml.Hosting.h>
#include <winrt/Windows.UI.Xaml.Media.h>
#include <winrt/Windows.UI.Xaml.Media.Imaging.h>
#include <winrt/Windows.UI.Xaml.Shapes.h>
#include <winrt/Windows.Storage.Streams.h>

#include <cstdio>
#include <map>
#include <memory>
#include <mutex>
#include <set>
#include <string>
#include <thread>
#include <vector>

using namespace winrt;
namespace wux = winrt::Windows::UI::Xaml;
namespace wuxm = winrt::Windows::UI::Xaml::Media;
namespace wuxs = winrt::Windows::UI::Xaml::Shapes;
namespace wuxc = winrt::Windows::UI::Xaml::Controls;
namespace wuxh = winrt::Windows::UI::Xaml::Hosting;
namespace wuc = winrt::Windows::UI::Composition;
using winrt::Windows::System::DispatcherQueue;

EXTERN_C IMAGE_DOS_HEADER __ImageBase; // this module's base address, from the linker

// {8FFD3A79-D250-41C6-94CE-88F2FFCF949E}
static const CLSID CLSID_Win11DockerTap = {0x8ffd3a79, 0xd250, 0x41c6, {0x94, 0xce, 0x88, 0xf2, 0xff, 0xcf, 0x94, 0x9e}};

// Versioned, so an older copy still loaded in Explorer is never mistaken for this one.
static const wchar_t kWindowClass[] = L"Win11Docker.TAP.v4";
static const ULONG_PTR kCommandTag = 0x57444B31; // 'WDK1'

// ---- the command Win11 Docker sends (keep in step with Taskbar/AppearanceClient.cs) ----

enum class Op : uint32_t { Apply = 1, Restore = 2, Dump = 3 };
// Image: a picture prepared by Win11 Docker (the blurred wallpaper behind the taskbar), read from
// Command::path. File format: int32 width, int32 height, then width*height BGRA pixels.
enum class Fill : uint32_t { Original = 0, Solid = 1, Acrylic = 2, Image = 3 };

#pragma pack(push, 4)
struct Command
{
    uint32_t version;   // 2 (1: without greyIcons)
    Op op;
    Fill fill;
    uint32_t argb;      // colour for Solid, tint for Acrylic: 0xAARRGGBB
    uint32_t hideLine;  // 1 = hide the taskbar's top line
    wchar_t path[260];  // Dump: file to write; Image: picture to show
    uint32_t greyIcons; // 1 = app icons (taskbar and tray) in black and white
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
    bool greyIcons = false;

    bool Grey() const { return active && greyIcons; }
};

// One icon on the taskbar or in the tray (see IsAppIcon). Only touched on its own UI thread.
struct IconTarget
{
    InstanceHandle handle = 0;
    DispatcherQueue queue{nullptr};
    wux::FrameworkElement image{nullptr};
    // While black and white: the element we added next to the icon and what hangs on it.
    wuxc::Panel panel{nullptr};
    wuxc::Border host{nullptr};
    wuc::SpriteVisual sprite{nullptr};
    wuc::CompositionVisualSurface surface{nullptr};
    wux::FrameworkElement::SizeChanged_revoker sizeChanged;
};

// D2D's saturation effect at 0 (black and white), for composition brushes. Composition takes
// effects as IGraphicsEffect objects that describe themselves through IGraphicsEffectD2D1Interop.
struct SaturationEffect : implements<SaturationEffect, winrt::Windows::Graphics::Effects::IGraphicsEffect,
                                     winrt::Windows::Graphics::Effects::IGraphicsEffectSource,
                                     ABI::Windows::Graphics::Effects::IGraphicsEffectD2D1Interop>
{
    hstring Name() { return m_name; }
    void Name(hstring const& name) { m_name = name; }

    HRESULT STDMETHODCALLTYPE GetEffectId(GUID* id) noexcept override
    {
        // CLSID_D2D1Saturation
        *id = {0x5cb2d9cf, 0x327d, 0x459f, {0xa0, 0xce, 0x40, 0xc0, 0xb2, 0x08, 0x6b, 0xf7}};
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE GetNamedPropertyMapping(LPCWSTR name, UINT* index,
        ABI::Windows::Graphics::Effects::GRAPHICS_EFFECT_PROPERTY_MAPPING* mapping) noexcept override
    {
        if (_wcsicmp(name, L"Saturation") != 0) return E_INVALIDARG;
        *index = 0; // D2D1_SATURATION_PROP_SATURATION
        *mapping = ABI::Windows::Graphics::Effects::GRAPHICS_EFFECT_PROPERTY_MAPPING_DIRECT;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE GetPropertyCount(UINT* count) noexcept override
    {
        *count = 1;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE GetProperty(UINT index, ABI::Windows::Foundation::IPropertyValue** value) noexcept override
    {
        *value = nullptr;
        if (index != 0) return E_INVALIDARG;
        try
        {
            auto v = winrt::Windows::Foundation::PropertyValue::CreateSingle(0.0f);
            *value = v.as<ABI::Windows::Foundation::IPropertyValue>().detach();
            return S_OK;
        }
        catch (...)
        {
            return to_hresult();
        }
    }

    HRESULT STDMETHODCALLTYPE GetSource(UINT index, ABI::Windows::Graphics::Effects::IGraphicsEffectSource** source) noexcept override
    {
        *source = nullptr;
        if (index != 0) return E_INVALIDARG;
        try
        {
            wuc::CompositionEffectSourceParameter parameter(L"source");
            *source = parameter.as<ABI::Windows::Graphics::Effects::IGraphicsEffectSource>().detach();
            return S_OK;
        }
        catch (...)
        {
            return to_hresult();
        }
    }

    HRESULT STDMETHODCALLTYPE GetSourceCount(UINT* count) noexcept override
    {
        *count = 1;
        return S_OK;
    }

private:
    hstring m_name = L"Grey";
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
                else if (IsAppIcon(type, name, relation.Parent))
                {
                    auto icon = std::make_shared<IconTarget>();
                    icon->handle = element.Handle;
                    icon->queue = DispatcherQueue::GetForCurrentThread();
                    auto object = ObjectOf(element.Handle);
                    icon->image = object ? object.try_as<wux::FrameworkElement>() : nullptr;
                    if (icon->image && icon->queue)
                    {
                        Look look;
                        {
                            std::lock_guard lock(m_lock);
                            m_icons.push_back(icon);
                            look = m_look;
                        }
                        // Always, so a newly found icon in colour is also swept of leftover
                        // covers; queued, so the tree is not changed in the middle of this call.
                        com_ptr<Tap> self;
                        self.copy_from(this);
                        icon->queue.TryEnqueue([self, icon] { self->IconApply(icon, self->CurrentLook().Grey()); });
                    }
                }
            }
            else
            {
                // Only the top of a removed subtree is reported (a whole taskbar button, say), so
                // everything below it goes too.
                std::vector<std::shared_ptr<IconTarget>> gone;
                {
                    std::lock_guard lock(m_lock);
                    std::set<InstanceHandle> removed{element.Handle};
                    bool grew = true;
                    while (grew)
                    {
                        grew = false;
                        for (auto& [handle, node] : m_nodes)
                            if (!removed.contains(handle) && removed.contains(node.parent))
                            {
                                removed.insert(handle);
                                grew = true;
                            }
                    }
                    for (auto handle : removed) m_nodes.erase(handle);
                    std::erase_if(m_targets, [&](const auto& t) { return removed.contains(t->handle); });
                    std::erase_if(m_icons, [&](const auto& t)
                    {
                        if (!removed.contains(t->handle)) return false;
                        gone.push_back(t);
                        return true;
                    });
                }
                // An icon leaving the tree takes its cover with it (later, not in the middle of
                // Explorer's own change). If it comes back, it is covered again then.
                com_ptr<Tap> self;
                self.copy_from(this);
                for (auto& icon : gone)
                    if (icon->host) icon->queue.TryEnqueue([self, icon] { self->IconUncover(*icon); });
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
            std::vector<std::shared_ptr<IconTarget>> icons;
            {
                std::lock_guard lock(m_lock);
                if (c.op == Op::Apply)
                {
                    m_look.active = true;
                    m_look.fill = c.fill;
                    m_look.argb = c.argb;
                    m_look.hideLine = c.hideLine != 0;
                    m_look.image = c.fill == Fill::Image ? std::wstring(c.path) : std::wstring();
                    m_look.greyIcons = c.version >= 2 && c.greyIcons != 0;
                }
                else
                {
                    m_look.active = false;
                }
                look = m_look;
                targets = m_targets;
                icons = m_icons;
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
            bool grey = look.Grey();
            for (auto& icon : icons)
                icon->queue.TryEnqueue([self, icon, grey] { self->IconApply(icon, grey); });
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

    // An icon to show in black and white: the Image named Icon in an app's taskbar button, the
    // picture of a tray icon, or the icon of Start and the other built-in buttons (Search, Task
    // View), which is an Image or an animated player named Icon.
    bool IsAppIcon(const std::wstring& type, const std::wstring& name, InstanceHandle parent)
    {
        std::lock_guard lock(m_lock);
        auto p = m_nodes.find(parent);
        if (p == m_nodes.end()) return false;
        auto gp = m_nodes.find(p->second.parent);
        if (gp == m_nodes.end()) return false;
        bool image = type == L"Windows.UI.Xaml.Controls.Image";
        if (image && name == L"Icon" && p->second.name == L"IconPanel" && gp->second.type == L"Taskbar.TaskListButton")
            return true;
        if (image && p->second.name == L"ContainerGrid" && gp->second.type == L"SystemTray.ImageIconContent")
            return true;
        if (name != L"Icon" || !(image || type == L"Microsoft.UI.Xaml.Controls.AnimatedVisualPlayer")) return false;
        InstanceHandle up = gp->second.parent;
        for (int depth = 0; up && depth < 3; depth++)
        {
            auto it = m_nodes.find(up);
            if (it == m_nodes.end()) return false;
            if (it->second.type == L"Taskbar.ExperienceToggleButton") return true;
            up = it->second.parent;
        }
        return false;
    }

    winrt::Windows::Foundation::IInspectable ObjectOf(InstanceHandle handle)
    {
        winrt::Windows::Foundation::IInspectable object{nullptr};
        if (!m_diagnostics) return nullptr;
        if (FAILED(m_diagnostics->GetIInspectableFromHandle(handle, reinterpret_cast<::IInspectable**>(put_abi(object)))))
            return nullptr;
        return object;
    }

    wuxs::Shape ShapeOf(InstanceHandle handle)
    {
        auto object = ObjectOf(handle);
        return object ? object.try_as<wuxs::Shape>() : nullptr;
    }

    Look CurrentLook()
    {
        std::lock_guard lock(m_lock);
        return m_look;
    }

    // ---- black and white icons (each on the icon's own UI thread) ----
    //
    // Next to each icon Image this puts an empty element of the same size and position, and hangs
    // a composition sprite on it that draws a live, desaturated copy of the icon (a visual surface
    // of the Image's own visual, through a D2D saturation effect). The copy covers the icon and
    // follows it: a new picture, the press and launch animations. Restoring removes the element.

    // Explorer recycles taskbar buttons: an icon can leave the tree and come back (or another
    // button can reuse its panel) while it is covered. So covers are never trusted to be tracked:
    // before covering, and whenever icons go back to colour, the icon's panel is swept of every
    // cover, including ones left by an earlier copy of this component.
    void IconApply(const std::shared_ptr<IconTarget>& icon, bool grey)
    {
        IconTarget& t = *icon;
        try
        {
            if (grey)
            {
                uint32_t index = 0;
                if (t.host && t.panel && t.panel.Children().IndexOf(t.host, index)) return; // still covered
                IconUncover(t);
                IconCover(icon);
            }
            else
            {
                IconUncover(t);
                if (auto panel = wuxm::VisualTreeHelper::GetParent(t.image).try_as<wuxc::Panel>())
                    SweepCovers(panel);
            }
        }
        catch (...)
        {
            Log(L"icon apply failed: 0x%08X", to_hresult());
        }
    }

    // A cover: an empty, click-through Border carrying a sprite with an effect brush. Nothing of
    // Explorer's own looks like that.
    static bool IsCover(const wux::UIElement& element)
    {
        auto border = element.try_as<wuxc::Border>();
        if (!border || border.Child() || border.IsHitTestVisible()) return false;
        auto sprite = wuxh::ElementCompositionPreview::GetElementChildVisual(border).try_as<wuc::SpriteVisual>();
        return sprite && sprite.Brush() && sprite.Brush().try_as<wuc::CompositionEffectBrush>();
    }

    static void SweepCovers(const wuxc::Panel& panel)
    {
        try
        {
            auto children = panel.Children();
            int removed = 0;
            for (int32_t i = static_cast<int32_t>(children.Size()) - 1; i >= 0; i--)
            {
                auto child = children.GetAt(static_cast<uint32_t>(i));
                if (!IsCover(child)) continue;
                wuxh::ElementCompositionPreview::SetElementChildVisual(child, nullptr);
                children.RemoveAt(static_cast<uint32_t>(i));
                removed++;
            }
            if (removed) Log(L"removed %d leftover icon cover(s)", removed);
        }
        catch (...)
        {
            Log(L"icon sweep failed: 0x%08X", to_hresult());
        }
    }

    void IconCover(const std::shared_ptr<IconTarget>& icon)
    {
        IconTarget& t = *icon;
        auto image = t.image;
        auto panel = wuxm::VisualTreeHelper::GetParent(image).try_as<wuxc::Panel>();
        if (!panel)
        {
            Log(L"icon %llu not covered: no panel", t.handle);
            return;
        }
        SweepCovers(panel);
        uint32_t index = 0;
        if (!panel.Children().IndexOf(image, index))
        {
            Log(L"icon %llu not covered: not in its panel", t.handle);
            return;
        }

        auto visual = wuxh::ElementCompositionPreview::GetElementVisual(image);
        auto compositor = visual.Compositor();

        wuxc::Border host;
        host.IsHitTestVisible(false);
        host.HorizontalAlignment(image.HorizontalAlignment());
        host.VerticalAlignment(image.VerticalAlignment());
        host.Margin(image.Margin());
        wuxc::Grid::SetRow(host, wuxc::Grid::GetRow(image));
        wuxc::Grid::SetColumn(host, wuxc::Grid::GetColumn(image));
        wuxc::Grid::SetRowSpan(host, wuxc::Grid::GetRowSpan(image));
        wuxc::Grid::SetColumnSpan(host, wuxc::Grid::GetColumnSpan(image));

        auto surface = compositor.CreateVisualSurface();
        surface.SourceVisual(visual);
        auto surfaceBrush = compositor.CreateSurfaceBrush(surface);
        surfaceBrush.Stretch(wuc::CompositionStretch::None);
        surfaceBrush.HorizontalAlignmentRatio(0);
        surfaceBrush.VerticalAlignmentRatio(0);

        auto effectBrush = GreyFactory(compositor).CreateBrush();
        effectBrush.SetSourceParameter(L"source", surfaceBrush);

        auto sprite = compositor.CreateSpriteVisual();
        sprite.Brush(effectBrush);

        // Follow the icon's own scale (Explorer animates it when pressed and on launch).
        auto follow = compositor.CreateExpressionAnimation(L"icon.Scale");
        follow.SetReferenceParameter(L"icon", visual);
        sprite.StartAnimation(L"Scale", follow);
        auto centre = compositor.CreateExpressionAnimation(L"icon.CenterPoint");
        centre.SetReferenceParameter(L"icon", visual);
        sprite.StartAnimation(L"CenterPoint", centre);

        t.host = host;
        t.sprite = sprite;
        t.surface = surface;
        t.panel = panel;
        IconResize(t);
        std::weak_ptr<IconTarget> weak = icon;
        com_ptr<Tap> self;
        self.copy_from(this);
        t.sizeChanged = image.SizeChanged(winrt::auto_revoke,
            [self, weak](const auto&, const auto&) { if (auto alive = weak.lock()) self->IconResize(*alive); });

        panel.Children().InsertAt(index + 1, host);
        wuxh::ElementCompositionPreview::SetElementChildVisual(host, sprite);
    }

    void IconResize(IconTarget& t)
    {
        try
        {
            if (!t.host) return;
            float w = static_cast<float>(t.image.ActualWidth()), h = static_cast<float>(t.image.ActualHeight());
            if (w <= 0 || h <= 0) return;
            t.host.Width(w);
            t.host.Height(h);
            t.surface.SourceSize({w, h});
            t.sprite.Size({w, h});
        }
        catch (...)
        {
            Log(L"icon resize failed: 0x%08X", to_hresult());
        }
    }

    void IconUncover(IconTarget& t)
    {
        t.sizeChanged.revoke();
        if (!t.host) return;
        try
        {
            wuxh::ElementCompositionPreview::SetElementChildVisual(t.host, nullptr);
            uint32_t index = 0;
            if (t.panel && t.panel.Children().IndexOf(t.host, index)) t.panel.Children().RemoveAt(index);
        }
        catch (...)
        {
            Log(L"icon restore failed: 0x%08X", to_hresult());
        }
        t.host = nullptr;
        t.sprite = nullptr;
        t.surface = nullptr;
        t.panel = nullptr;
    }

    // One effect factory per compositor (one per UI thread).
    static wuc::CompositionEffectFactory GreyFactory(const wuc::Compositor& compositor)
    {
        thread_local wuc::CompositionEffectFactory factory{nullptr};
        thread_local wuc::Compositor owner{nullptr};
        if (!factory || owner != compositor)
        {
            factory = compositor.CreateEffectFactory(make<SaturationEffect>());
            owner = compositor;
        }
        return factory;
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
        Log(L"dumped %zu elements, %zu targets, %zu icons", m_nodes.size(), m_targets.size(), m_icons.size());
    }

    void EnsureWindow();

    com_ptr<IXamlDiagnostics> m_diagnostics;
    std::mutex m_lock;                                // guards m_nodes, m_targets, m_look
    std::map<InstanceHandle, Node> m_nodes;
    std::vector<std::shared_ptr<Target>> m_targets;
    std::vector<std::shared_ptr<IconTarget>> m_icons;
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
            if (c.version == 1 || c.version == 2) g_tap->Handle(c);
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
    // The window's title is this file's name (Win11DockerTAP-<hash>.dll), so Win11 Docker talks
    // only to the build it ships, not to an older copy still loaded in this Explorer.
    wchar_t file[MAX_PATH] = L"";
    GetModuleFileNameW(wc.hInstance, file, MAX_PATH);
    const wchar_t* name = wcsrchr(file, L'\\');
    name = name ? name + 1 : file;
    m_window = CreateWindowExW(0, kWindowClass, name, 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, wc.hInstance, nullptr);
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
