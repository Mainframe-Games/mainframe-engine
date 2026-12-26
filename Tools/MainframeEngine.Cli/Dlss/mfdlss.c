#include "mfdlss.h"

#include <stdbool.h>
#include <stdlib.h>
#include <string.h>
#include <wchar.h>

#include "nvsdk_ngx_vk.h"
#include "nvsdk_ngx_helpers.h"
#include "nvsdk_ngx_helpers_vk.h"

struct mfdlss_feature {
    NVSDK_NGX_Handle *handle;
    NVSDK_NGX_Parameter *params;
};

/* NGX keeps the strings it is given, so they live as long as the process. */
static struct {
    wchar_t *data_path;
    const wchar_t *library_paths[1];
    NVSDK_NGX_FeatureCommonInfo info;
} g_common;
static NVSDK_NGX_Parameter *g_caps;

/* UTF-8 to wchar_t (UTF-32 on Linux) without the C locale, which a .NET process leaves at "C". */
static wchar_t *widen(const char *text)
{
    const unsigned char *s = (const unsigned char *)(text ? text : "");
    wchar_t *out = malloc((strlen((const char *)s) + 1) * sizeof(wchar_t));
    size_t n = 0;
    if (!out)
        return NULL;
    while (*s) {
        uint32_t c = *s++;
        int more = c >= 0xF0 ? 3 : c >= 0xE0 ? 2 : c >= 0xC0 ? 1 : 0;
        if (more)
            c &= 0x3Fu >> more;
        while (more-- && (*s & 0xC0) == 0x80)
            c = (c << 6) | (*s++ & 0x3F);
        out[n++] = (wchar_t)c;
    }
    out[n] = 0;
    return out;
}

static void prepare(const mfdlss_app *app)
{
    if (g_common.data_path)
        return;
    g_common.data_path = widen(app->data_path);
    g_common.library_paths[0] = widen(app->library_path);
    g_common.info.PathListInfo.Path = g_common.library_paths;
    g_common.info.PathListInfo.Length = 1;
    g_common.info.LoggingInfo.MinimumLoggingLevel = NVSDK_NGX_LOGGING_LEVEL_OFF;
}

static NVSDK_NGX_FeatureDiscoveryInfo discovery(const mfdlss_app *app)
{
    NVSDK_NGX_FeatureDiscoveryInfo info;
    prepare(app);
    memset(&info, 0, sizeof info);
    info.SDKVersion = NVSDK_NGX_Version_API;
    info.FeatureID = NVSDK_NGX_Feature_SuperSampling;
    info.Identifier.IdentifierType = NVSDK_NGX_Application_Identifier_Type_Project_Id;
    info.Identifier.v.ProjectDesc.ProjectId = app->project_id;
    info.Identifier.v.ProjectDesc.EngineType = NVSDK_NGX_ENGINE_TYPE_CUSTOM;
    info.Identifier.v.ProjectDesc.EngineVersion = app->engine_version;
    info.ApplicationDataPath = g_common.data_path;
    info.FeatureInfo = &g_common.info;
    return info;
}

static void copy_names(const VkExtensionProperties *found, uint32_t n, const char **names, uint32_t capacity, uint32_t *count)
{
    for (uint32_t i = 0; i < n && i < capacity; i++)
        names[i] = strdup(found[i].extensionName);
    *count = n;
}

int32_t mfdlss_abi(void) { return MFDLSS_ABI; }

mfdlss_result mfdlss_instance_extensions(const mfdlss_app *app, const char **names, uint32_t capacity, uint32_t *count)
{
    NVSDK_NGX_FeatureDiscoveryInfo info = discovery(app);
    VkExtensionProperties *found = NULL;
    uint32_t n = 0;
    *count = 0;
    NVSDK_NGX_Result r = NVSDK_NGX_VULKAN_GetFeatureInstanceExtensionRequirements(&info, &n, &found);
    if (NVSDK_NGX_SUCCEED(r))
        copy_names(found, n, names, capacity, count);
    return r;
}

mfdlss_result mfdlss_device_extensions(const mfdlss_app *app, VkInstance instance, VkPhysicalDevice gpu,
                                       const char **names, uint32_t capacity, uint32_t *count)
{
    NVSDK_NGX_FeatureDiscoveryInfo info = discovery(app);
    VkExtensionProperties *found = NULL;
    uint32_t n = 0;
    *count = 0;
    NVSDK_NGX_Result r = NVSDK_NGX_VULKAN_GetFeatureDeviceExtensionRequirements(instance, gpu, &info, &n, &found);
    if (NVSDK_NGX_SUCCEED(r))
        copy_names(found, n, names, capacity, count);
    return r;
}

mfdlss_result mfdlss_support(const mfdlss_app *app, VkInstance instance, VkPhysicalDevice gpu, uint32_t *support)
{
    NVSDK_NGX_FeatureDiscoveryInfo info = discovery(app);
    NVSDK_NGX_FeatureRequirement requirement;
    memset(&requirement, 0, sizeof requirement);
    NVSDK_NGX_Result r = NVSDK_NGX_VULKAN_GetFeatureRequirements(instance, gpu, &info, &requirement);
    *support = (uint32_t)requirement.FeatureSupported;
    return r;
}

mfdlss_result mfdlss_init(const mfdlss_app *app, VkInstance instance, VkPhysicalDevice gpu, VkDevice device,
                          PFN_vkGetInstanceProcAddr gipa, PFN_vkGetDeviceProcAddr gdpa)
{
    prepare(app);
    NVSDK_NGX_Result r = NVSDK_NGX_VULKAN_Init_with_ProjectID(app->project_id, NVSDK_NGX_ENGINE_TYPE_CUSTOM, app->engine_version,
        g_common.data_path, instance, gpu, device, gipa, gdpa, &g_common.info, NVSDK_NGX_Version_API);
    if (NVSDK_NGX_FAILED(r))
        return r;
    r = NVSDK_NGX_VULKAN_GetCapabilityParameters(&g_caps);
    if (NVSDK_NGX_SUCCEED(r)) {
        int available = 0;
        NVSDK_NGX_Parameter_GetI(g_caps, NVSDK_NGX_Parameter_SuperSampling_Available, &available);
        if (!available) {
            int why = 0;
            NVSDK_NGX_Parameter_GetI(g_caps, NVSDK_NGX_Parameter_SuperSampling_FeatureInitResult, &why);
            r = why ? (NVSDK_NGX_Result)why : NVSDK_NGX_Result_FAIL_FeatureNotSupported;
        }
    }
    if (NVSDK_NGX_FAILED(r))
        mfdlss_shutdown(device);
    return r;
}

mfdlss_result mfdlss_optimal(uint32_t output_width, uint32_t output_height, int32_t quality, uint32_t sizes[6])
{
    float sharpness = 0;
    if (!g_caps)
        return NVSDK_NGX_Result_FAIL_NotInitialized;
    return NGX_DLSS_GET_OPTIMAL_SETTINGS(g_caps, output_width, output_height, (NVSDK_NGX_PerfQuality_Value)quality,
        &sizes[0], &sizes[1], &sizes[4], &sizes[5], &sizes[2], &sizes[3], &sharpness);
}

mfdlss_result mfdlss_create(VkDevice device, VkCommandBuffer commands, const mfdlss_create_desc *desc, mfdlss_feature **feature)
{
    static const char *const presets[] = {
        NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_DLAA, NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_Quality,
        NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_Balanced, NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_Performance,
        NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_UltraPerformance, NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_UltraQuality,
    };
    *feature = NULL;
    if (!g_caps)
        return NVSDK_NGX_Result_FAIL_NotInitialized;
    mfdlss_feature *f = calloc(1, sizeof *f);
    if (!f)
        return NVSDK_NGX_Result_Fail;
    NVSDK_NGX_Result r = NVSDK_NGX_VULKAN_AllocateParameters(&f->params);
    if (NVSDK_NGX_SUCCEED(r)) {
        /* NGX picks the network by quality mode: the same one for all, so that the mode only names the scale. */
        for (size_t i = 0; i < sizeof presets / sizeof *presets; i++)
            NVSDK_NGX_Parameter_SetUI(f->params, presets[i], desc->preset);
        NVSDK_NGX_DLSS_Create_Params create;
        memset(&create, 0, sizeof create);
        create.Feature.InWidth = desc->render_width;
        create.Feature.InHeight = desc->render_height;
        create.Feature.InTargetWidth = desc->output_width;
        create.Feature.InTargetHeight = desc->output_height;
        create.Feature.InPerfQualityValue = (NVSDK_NGX_PerfQuality_Value)desc->quality;
        create.InFeatureCreateFlags = desc->flags;
        r = NGX_VULKAN_CREATE_DLSS_EXT1(device, commands, 1, 1, &f->handle, f->params, &create);
    }
    if (NVSDK_NGX_FAILED(r)) {
        if (f->params)
            NVSDK_NGX_VULKAN_DestroyParameters(f->params);
        free(f);
        return r;
    }
    *feature = f;
    return r;
}

static NVSDK_NGX_Resource_VK resource(const mfdlss_image *i, bool write)
{
    VkImageSubresourceRange range = {i->aspect, 0, 1, 0, 1};
    return NVSDK_NGX_Create_ImageView_Resource_VK(i->view, i->image, range, i->format, i->width, i->height, write);
}

mfdlss_result mfdlss_evaluate(mfdlss_feature *feature, VkCommandBuffer commands, const mfdlss_eval_desc *desc)
{
    NVSDK_NGX_Resource_VK color = resource(&desc->color, false), depth = resource(&desc->depth, false);
    NVSDK_NGX_Resource_VK motion = resource(&desc->motion, false), output = resource(&desc->output, true);
    NVSDK_NGX_VK_DLSS_Eval_Params eval;
    memset(&eval, 0, sizeof eval);
    eval.Feature.pInColor = &color;
    eval.Feature.pInOutput = &output;
    eval.pInDepth = &depth;
    eval.pInMotionVectors = &motion;
    eval.InJitterOffsetX = desc->jitter_x;
    eval.InJitterOffsetY = desc->jitter_y;
    eval.InRenderSubrectDimensions.Width = desc->render_width;
    eval.InRenderSubrectDimensions.Height = desc->render_height;
    eval.InReset = desc->reset;
    eval.InMVScaleX = desc->motion_scale_x; /* NGX's helper reads 0 as 1 */
    eval.InMVScaleY = desc->motion_scale_y;
    eval.InFrameTimeDeltaInMsec = desc->frame_ms;
    return NGX_VULKAN_EVALUATE_DLSS_EXT(commands, feature->handle, feature->params, &eval);
}

mfdlss_result mfdlss_release(mfdlss_feature *feature)
{
    if (!feature)
        return NVSDK_NGX_Result_Success;
    NVSDK_NGX_Result r = NVSDK_NGX_VULKAN_ReleaseFeature(feature->handle);
    NVSDK_NGX_VULKAN_DestroyParameters(feature->params);
    free(feature);
    return r;
}

mfdlss_result mfdlss_shutdown(VkDevice device)
{
    if (g_caps) {
        NVSDK_NGX_VULKAN_DestroyParameters(g_caps);
        g_caps = NULL;
    }
    return NVSDK_NGX_VULKAN_Shutdown1(device);
}
