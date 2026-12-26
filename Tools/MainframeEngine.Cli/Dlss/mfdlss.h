/* mfdlss: a small C ABI over NVIDIA NGX (DLSS Super Resolution on Vulkan) for MainframeEngine/Src/Rendering/Dlss.
 * It holds none of NVIDIA's code. `mfe add dlss` compiles it on the developer's machine against the DLSS SDK's headers and
 * links libnvsdk_ngx.a. One NGX instance per process, NGX's own rule. Not thread-safe: call it from the thread that records. */
#ifndef MFDLSS_H
#define MFDLSS_H
#include <stdint.h>
#include <vulkan/vulkan.h>

#define MFDLSS_API __attribute__((visibility("default")))
#define MFDLSS_ABI 1 /* MfDlss.Abi */

/* An NVSDK_NGX_Result: 1 is success, 0xBADxxxxx a failure. */
typedef uint32_t mfdlss_result;
typedef struct mfdlss_feature mfdlss_feature;

typedef struct mfdlss_app {
    const char *project_id; /* a GUID that stays the same for the game */
    const char *engine_version;
    const char *data_path;    /* a writable folder for NGX's own files */
    const char *library_path; /* the folder with libnvidia-ngx-dlss.so.* */
} mfdlss_app;

typedef struct mfdlss_create_desc {
    uint32_t render_width, render_height;
    uint32_t output_width, output_height;
    int32_t quality; /* NVSDK_NGX_PerfQuality_Value */
    uint32_t preset; /* NVSDK_NGX_DLSS_Hint_Render_Preset */
    int32_t flags;   /* NVSDK_NGX_DLSS_Feature_Flags */
} mfdlss_create_desc;

typedef struct mfdlss_image {
    VkImage image;
    VkImageView view;
    VkFormat format;
    VkImageAspectFlags aspect;
    uint32_t width, height;
} mfdlss_image;

typedef struct mfdlss_eval_desc {
    mfdlss_image color, depth, motion, output;
    float jitter_x, jitter_y; /* render pixels */
    float motion_scale_x, motion_scale_y;
    uint32_t render_width, render_height;
    float frame_ms;
    int32_t reset;
} mfdlss_eval_desc;

MFDLSS_API int32_t mfdlss_abi(void);

/* Before the instance and the device. `names` receives at most `capacity` pointers that stay valid, `count` the full number. */
MFDLSS_API mfdlss_result mfdlss_instance_extensions(const mfdlss_app *app, const char **names, uint32_t capacity, uint32_t *count);
MFDLSS_API mfdlss_result mfdlss_device_extensions(const mfdlss_app *app, VkInstance instance, VkPhysicalDevice gpu,
                                                  const char **names, uint32_t capacity, uint32_t *count);
/* `support` is an NVSDK_NGX_Feature_Support_Result: 0 is supported. */
MFDLSS_API mfdlss_result mfdlss_support(const mfdlss_app *app, VkInstance instance, VkPhysicalDevice gpu, uint32_t *support);

MFDLSS_API mfdlss_result mfdlss_init(const mfdlss_app *app, VkInstance instance, VkPhysicalDevice gpu, VkDevice device,
                                     PFN_vkGetInstanceProcAddr gipa, PFN_vkGetDeviceProcAddr gdpa);
/* The render sizes that a quality mode takes: the best one, the smallest and the largest. */
MFDLSS_API mfdlss_result mfdlss_optimal(uint32_t output_width, uint32_t output_height, int32_t quality, uint32_t sizes[6]);
/* Records work into `commands`, which must run before the first evaluate. */
MFDLSS_API mfdlss_result mfdlss_create(VkDevice device, VkCommandBuffer commands, const mfdlss_create_desc *desc, mfdlss_feature **feature);
MFDLSS_API mfdlss_result mfdlss_evaluate(mfdlss_feature *feature, VkCommandBuffer commands, const mfdlss_eval_desc *desc);
/* The GPU must have finished every evaluate of the feature. */
MFDLSS_API mfdlss_result mfdlss_release(mfdlss_feature *feature);
MFDLSS_API mfdlss_result mfdlss_shutdown(VkDevice device);
#endif
