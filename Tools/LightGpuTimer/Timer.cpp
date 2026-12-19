// Editor-only D3D11 timestamp queries. The immediate context belongs to Unity's render thread.
#include <d3d11.h>
#include <wrl/client.h>
#include <mutex>

using Microsoft::WRL::ComPtr;
namespace {
constexpr int Stages = 8;
enum Status { Failed = -1, Waiting, Complete, Disjoint };
struct Timer {
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<ID3D11Query> clock, stamp[Stages + 1];
    double ms[Stages]{};
    Status status = Waiting;
    bool ended = false;

    bool create(ID3D11Resource* texture) {
        ComPtr<ID3D11Device> device;
        texture->GetDevice(&device);
        device->GetImmediateContext(&context);
        D3D11_QUERY_DESC desc{D3D11_QUERY_TIMESTAMP_DISJOINT, 0};
        if (FAILED(device->CreateQuery(&desc, &clock))) return false;
        desc.Query = D3D11_QUERY_TIMESTAMP;
        for (auto& q : stamp)
            if (FAILED(device->CreateQuery(&desc, &q))) return false;
        return true;
    }

    Status poll() {
        D3D11_QUERY_DATA_TIMESTAMP_DISJOINT info{};
        constexpr UINT flags = D3D11_ASYNC_GETDATA_DONOTFLUSH;
        HRESULT hr = context->GetData(clock.Get(), &info, sizeof(info), flags);
        if (hr != S_OK) return hr == S_FALSE ? Waiting : Failed;
        if (info.Disjoint || !info.Frequency) return Disjoint;
        UINT64 previous = 0;
        for (int i = 0; i <= Stages; i++) {
            UINT64 now = 0;
            hr = context->GetData(stamp[i].Get(), &now, sizeof(now), flags);
            if (hr != S_OK) return hr == S_FALSE ? Waiting : Failed;
            if (now < previous) return Disjoint;
            if (i) ms[i-1] = double(now - previous) * 1000.0 / info.Frequency;
            previous = now;
        }
        return Complete;
    }
};

std::mutex gate;
Timer timer;
int session = 0;
unsigned generation = 0;

// Low four bits select the timestamp. Ignore queued callbacks after window close or reload.
void __stdcall render(int id) {
    std::lock_guard<std::mutex> lock(gate);
    if (!session || (id & ~15) != session) return;
    int i = id & 15;
    if (i > Stages) {
        if (timer.ended && timer.status == Waiting) timer.status = timer.poll();
        return;
    }
    if (!i) {
        timer.ended = false;
        timer.context->Begin(timer.clock.Get());
    }
    timer.context->End(timer.stamp[i].Get());
    if (i == Stages) {
        timer.context->End(timer.clock.Get());
        timer.ended = true;
    }
}
}

#define API extern "C" __declspec(dllexport)
API int OpenTimer(ID3D11Resource* texture, void** callback) {
    std::lock_guard<std::mutex> lock(gate);
    if (session || !texture) return 0;
    if (!timer.create(texture)) { timer = Timer{}; return 0; }
    *callback = reinterpret_cast<void*>(&render);
    generation = generation % 0x7ffffff + 1;
    session = int(generation << 4);
    return session;
}

API int ReadTimer(int token, double* output, int count) {
    std::lock_guard<std::mutex> lock(gate);
    if (!session || token != session || count != Stages) return Failed;
    Status state = timer.status;
    if (state == Complete)
        for (int i = 0; i < Stages; i++) output[i] = timer.ms[i];
    if (state != Waiting) {
        timer.ended = false;
        timer.status = Waiting;
    }
    return state;
}

API void CloseTimer(int token) {
    std::lock_guard<std::mutex> lock(gate);
    if (token != session) return;
    session = 0;
    timer = Timer{};
}
