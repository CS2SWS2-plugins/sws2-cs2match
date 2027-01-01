// Header-only MM:S integration, without engine calls or HL2SDK dependencies.
#include <cstring>
#include <array>
#include <cmath>
using CPlayerSlot = int;
#include "ISmmPlugin.h"
#include "ics2kz.h"

struct Run {
    bool started{};
    int milliseconds{};
    uint64_t id{};
};

class MatchTimer final : public ISmmPlugin, public IMetamodListener, public ICS2KZEventListener {
    ISmmAPI *mm{};
    ICS2KZ *kz{};
    PluginId owner{};
    std::array<Run, 64> runs{};
public:
    int version = METAMOD_PLAPI_VERSION;
    int GetApiVersion() override { return version; }
    bool Load(PluginId, ISmmAPI *api, char *, size_t, bool) override {
        mm = api;
        mm->AddListener(this, this);
        return true;
    }
    bool Unload(char *, size_t) override {
        if (kz) kz->UnregisterEventListener(this);
        kz = nullptr;
        mm = nullptr;
        return true;
    }
    void OnPluginUnload(PluginId id) override {
        if (id == owner) kz = nullptr;
    }
    bool begin() {
        runs = {};
        if (!mm) return false;
        if (kz) return true;
        auto api = static_cast<ICS2KZ *>(mm->MetaFactory(CS2KZ_INTERFACE, nullptr, &owner));
        if (!api || !api->RegisterEventListener(this)) return false;
        kz = api;
        return true;
    }
    void OnTimerStartPost(int slot, const KZCourseInfo &course) override {
        if (!kz || unsigned(slot) >= runs.size() || runs[slot].milliseconds) return;
        runs[slot] = {strcasecmp(course.name, "Main") == 0, 0, kz->GetSteamID64(slot)};
    }
    void OnTimerStoppedPost(int slot, const KZCourseInfo &) override { OnTimerInvalidatedPost(slot); }
    void OnTimerInvalidatedPost(int slot) override {
        if (unsigned(slot) < runs.size()) runs[slot].started = false;
    }
    void OnTimerEndPost(int slot, const KZCourseInfo &course, float seconds, uint32_t) override {
        if (!kz || unsigned(slot) >= runs.size() || !std::isfinite(seconds) ||
            seconds <= 0 || seconds > 2000000 || strcasecmp(course.name, "Main")) return;
        auto &run = runs[slot];
        if (run.started && !run.milliseconds && run.id == kz->GetSteamID64(slot))
            run.milliseconds = int(std::round(double(seconds) * 1000));
        run.started = false;
    }
    int read(int slot, uint64_t id) const {
        if (unsigned(slot) >= runs.size() || runs[slot].id != id) return 0;
        return runs[slot].milliseconds;
    }
    const char *GetAuthor() override { return "CS2SWS2-plugins"; }
    const char *GetName() override { return "SWS2 Match Timer"; }
    const char *GetDescription() override { return "CS2KZ main course results"; }
    const char *GetURL() override { return "https://github.com/CS2SWS2-plugins/sws2-cs2match"; }
    const char *GetLicense() override { return "GPL-3.0"; }
    const char *GetVersion() override { return "1.0"; }
    const char *GetDate() override { return __DATE__; }
    const char *GetLogTag() override { return "MatchTimer"; }
};

static MatchTimer timer;
// MM:S 18 switched hook providers. The listener and factory methods used here
// are identical in 17 and 18. This plugin does not install engine hooks.
SMM_API ISmmPlugin *CreateInterface_MMS(const MetamodVersionInfo *info, const MetamodLoaderInfo *) {
    timer.version = info->pl_max >= 18 ? 18 : 17;
    return info->pl_min <= timer.version && info->pl_max >= timer.version ? &timer : nullptr;
}
SMM_API int match_begin() { return timer.begin(); }
SMM_API int match_read(int slot, uint64_t id) { return timer.read(slot, id); }
