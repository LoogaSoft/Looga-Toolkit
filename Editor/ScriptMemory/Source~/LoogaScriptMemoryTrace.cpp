// Writes a line with the calling scripts when the script heap of Mono grows, and for each large script object.
// It uses only public functions of the Mono runtime. The events run on the thread that allocates.
#include <windows.h>
#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>

#define EXPORT extern "C" __declspec(dllexport)
#define MONO(result, name, ...) typedef result (*name##_t)(__VA_ARGS__); static name##_t name

MONO(void*, mono_profiler_create, void*);
MONO(void, mono_profiler_set_gc_allocation_callback, void*, void*);
MONO(void, mono_profiler_set_gc_resize_callback, void*, void*);
MONO(unsigned, mono_object_get_size, void*);
MONO(void*, mono_object_get_class, void*);
MONO(void*, mono_method_get_class, void*);
MONO(const char*, mono_method_get_name, void*);
MONO(const char*, mono_class_get_name, void*);
MONO(const char*, mono_class_get_namespace, void*);
MONO(void*, mono_class_get_nesting_type, void*);
MONO(int64_t, mono_gc_get_heap_size, void);

typedef int (*StackWalk)(void* method, int offset, int il, int managed, void* data);
MONO(void, mono_stack_walk_no_il, StackWalk, void*);

static const int MaximumFrames = 24;
// The file of the large objects stops at this size. The file of the growth is always small.
static const LONG64 MaximumBlockFile = 16 << 20;

static HANDLE s_growthFile = INVALID_HANDLE_VALUE;
static HANDLE s_blockFile = INVALID_HANDLE_VALUE;
static void* s_profiler;
static volatile LONG64 s_heap;
static volatile LONG64 s_blockFileSize;
static volatile unsigned s_smallestBlock;
// The growth of the allocation that runs on this thread now.
static __declspec(thread) LONG64 t_growth;

struct Text
{
    char data[6000];
    int length;
    int frames;
};

static void Add(Text* text, const char* format, ...)
{
    int room = (int)sizeof(text->data) - text->length;
    if (room < 2) return;

    va_list arguments;
    va_start(arguments, format);
    int length = _vsnprintf_s(text->data + text->length, room, _TRUNCATE, format, arguments);
    va_end(arguments);
    text->length = length < 0 ? (int)sizeof(text->data) - 1 : text->length + length;
}

// A lambda or an iterator is in a hidden type, so the name is the one of the outer type.
static void AddClass(Text* text, void* type)
{
    for (void* outer = mono_class_get_nesting_type(type); outer; outer = mono_class_get_nesting_type(type)) type = outer;
    const char* space = mono_class_get_namespace(type);
    if (space && *space) Add(text, "%s.", space);
    Add(text, "%s", mono_class_get_name(type));
}

static int OnFrame(void* method, int offset, int il, int managed, void* data)
{
    Text* text = (Text*)data;
    if (method)
    {
        Add(text, text->frames ? " < " : "\t");
        AddClass(text, mono_method_get_class(method));
        Add(text, ":%s", mono_method_get_name(method));
        text->frames++;
    }
    return text->frames >= MaximumFrames;
}

static void OnResize(void* profiler, uintptr_t size)
{
    // The garbage collector holds its lock here. The allocation event after it writes the line.
    LONG64 growth = (LONG64)size - InterlockedExchange64(&s_heap, (LONG64)size);
    if (growth > 0) t_growth += growth;
}

static void OnAllocation(void* profiler, void* object)
{
    LONG64 growth = t_growth;
    unsigned size = mono_object_get_size(object);
    if (!growth && (size < s_smallestBlock || s_blockFileSize > MaximumBlockFile)) return;

    t_growth = 0;
    Text text;
    text.length = 0;
    text.frames = 0;
    SYSTEMTIME time;
    GetLocalTime(&time);
    Add(&text, "%04d-%02d-%02dT%02d:%02d:%02d.%03d\t%lld\t%lld\t%u\t", time.wYear, time.wMonth, time.wDay, time.wHour, time.wMinute,
        time.wSecond, time.wMilliseconds, growth, s_heap, size);
    AddClass(&text, mono_object_get_class(object));
    mono_stack_walk_no_il(OnFrame, &text);
    if (text.length > (int)sizeof(text.data) - 2) text.length = (int)sizeof(text.data) - 2;
    text.data[text.length++] = '\n';

    // One write for each line, so the lines of different threads do not mix.
    DWORD written;
    if (growth) WriteFile(s_growthFile, text.data, (DWORD)text.length, &written, NULL);
    if (size < s_smallestBlock) return;
    WriteFile(s_blockFile, text.data, (DWORD)text.length, &written, NULL);
    InterlockedExchangeAdd64(&s_blockFileSize, text.length);
}

static HANDLE Open(const wchar_t* path)
{
    return CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, NULL, OPEN_ALWAYS, 0, NULL);
}

// Returns 0 when the trace runs. A second call, for example after a script reload, changes only the smallest size.
EXPORT int LoogaScriptMemoryStart(const wchar_t* growthPath, const wchar_t* blockPath, unsigned smallestBlock)
{
    if (!s_profiler)
    {
        HMODULE mono = GetModuleHandleW(L"mono-2.0-bdwgc.dll");
        if (!mono) return 1;
#define LOAD(name) name = (name##_t)GetProcAddress(mono, #name); if (!name) return 2
        LOAD(mono_profiler_create); LOAD(mono_profiler_set_gc_allocation_callback); LOAD(mono_profiler_set_gc_resize_callback);
        LOAD(mono_object_get_size); LOAD(mono_object_get_class); LOAD(mono_method_get_class); LOAD(mono_method_get_name);
        LOAD(mono_class_get_name); LOAD(mono_class_get_namespace); LOAD(mono_class_get_nesting_type);
        LOAD(mono_gc_get_heap_size); LOAD(mono_stack_walk_no_il);

        if (s_growthFile == INVALID_HANDLE_VALUE) s_growthFile = Open(growthPath);
        if (s_blockFile == INVALID_HANDLE_VALUE) s_blockFile = Open(blockPath);
        if (s_growthFile == INVALID_HANDLE_VALUE || s_blockFile == INVALID_HANDLE_VALUE) return 3;

        // Mono keeps the events until the editor closes, so the library must stay loaded.
        HMODULE self;
        GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_PIN | GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, (LPCWSTR)&LoogaScriptMemoryStart, &self);
        s_profiler = mono_profiler_create((void*)&s_heap);
    }
    s_smallestBlock = smallestBlock;
    InterlockedExchange64(&s_heap, mono_gc_get_heap_size());
    mono_profiler_set_gc_resize_callback(s_profiler, (void*)OnResize);
    mono_profiler_set_gc_allocation_callback(s_profiler, (void*)OnAllocation);
    return 0;
}

EXPORT void LoogaScriptMemoryStop()
{
    if (!s_profiler) return;

    mono_profiler_set_gc_allocation_callback(s_profiler, NULL);
    mono_profiler_set_gc_resize_callback(s_profiler, NULL);
}
