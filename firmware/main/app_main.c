#include "bsp/display.h"
#include "bsp/led.h"
#include "cJSON.h"
#include "esp_heap_caps.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "mbedtls/base64.h"
#include "serial_link.h"
#include "soundpad_ui.h"
#include <stdlib.h>
#include <string.h>

#define CONNECTION_TIMEOUT_MS 5000

static bool s_connected;
static bool s_audio_running = true;
static int s_active_sounds;

static const char *json_string(const cJSON *object, const char *name, const char *fallback)
{
    cJSON *value = cJSON_GetObjectItemCaseSensitive(object, name);
    return cJSON_IsString(value) && value->valuestring ? value->valuestring : fallback;
}

static int json_int(const cJSON *object, const char *name, int fallback)
{
    cJSON *value = cJSON_GetObjectItemCaseSensitive(object, name);
    return cJSON_IsNumber(value) ? value->valueint : fallback;
}

static bool json_bool(const cJSON *object, const char *name, bool fallback)
{
    cJSON *value = cJSON_GetObjectItemCaseSensitive(object, name);
    return cJSON_IsBool(value) ? cJSON_IsTrue(value) : fallback;
}

static void app_update_led(void)
{
    uint8_t red = 24;
    uint8_t green = 8;
    uint8_t blue = 0;
    if (s_connected && s_audio_running) {
        if (s_active_sounds > 0) {
            red = 4;
            green = 12;
            blue = 28;
        } else {
            red = 0;
            green = 24;
            blue = 8;
        }
    } else if (s_connected) {
        red = 24;
        green = 4;
        blue = 4;
    }
    bsp_led_set_rgb(BSP_LED_STATUS, red, green, blue);
}

static void app_set_connected(bool connected, const char *detail)
{
    if (s_connected != connected || detail) {
        s_connected = connected;
        soundpad_ui_set_connection(connected, detail);
        app_update_led();
    }
}

static void app_handle_key_config(const cJSON *message)
{
    int slot = json_int(message, "slot", -1);
    if (slot < 0 || slot >= SOUNDPAD_SLOTS) {
        return;
    }

    uint8_t *icon = NULL;
    cJSON *encoded = cJSON_GetObjectItemCaseSensitive(message, "icon");
    if (cJSON_IsString(encoded) && encoded->valuestring && encoded->valuestring[0]) {
        icon = heap_caps_malloc(SOUNDPAD_ICON_BYTES, MALLOC_CAP_8BIT);
        if (icon) {
            size_t decoded_length = 0;
            int result = mbedtls_base64_decode(icon, SOUNDPAD_ICON_BYTES, &decoded_length,
                                               (const unsigned char *)encoded->valuestring,
                                               strlen(encoded->valuestring));
            if (result != 0 || decoded_length != SOUNDPAD_ICON_BYTES) {
                heap_caps_free(icon);
                icon = NULL;
            }
        }
    }

    soundpad_key_config_t config = {
        .slot = slot,
        .id = json_string(message, "id", ""),
        .label = json_string(message, "label", ""),
        .color = (uint32_t)json_int(message, "color", 0x26364A),
        .text_color = (uint32_t)json_int(message, "textColor", 0xF4F7FB),
        .long_press_ms = (uint32_t)json_int(message, "longPressMs", 0),
        .confirmation = json_bool(message, "confirmation", false),
        .disabled = json_bool(message, "disabled", false),
        .icon = icon,
    };
    soundpad_ui_set_key(&config);
    if (icon) {
        heap_caps_free(icon);
    }
}

static void app_handle_message(const cJSON *message)
{
    if (!cJSON_IsObject(message)) {
        return;
    }
    const char *type = json_string(message, "type", "");
    if (type[0] == '\0') {
        return;
    }
    app_set_connected(true, NULL);

    if (strcmp(type, "hello") == 0) {
        serial_link_send_ready();
        soundpad_ui_set_connection(true, "正在同步配置");
    } else if (strcmp(type, "ping") == 0) {
        serial_link_send_pong();
    } else if (strcmp(type, "page_begin") == 0) {
        soundpad_ui_begin_page(json_int(message, "page", 0),
                               json_int(message, "pageCount", 1),
                               json_string(message, "pageName", "主页面"),
                               json_string(message, "profileName", "默认方案"));
    } else if (strcmp(type, "key") == 0) {
        app_handle_key_config(message);
    } else if (strcmp(type, "page_end") == 0) {
        soundpad_ui_end_page();
        app_set_connected(true, "已连接");
    } else if (strcmp(type, "key_state") == 0) {
        soundpad_ui_set_key_state(json_string(message, "id", ""),
                                  json_bool(message, "active", false),
                                  json_bool(message, "confirmation", false));
    } else if (strcmp(type, "state") == 0) {
        s_audio_running = json_bool(message, "audioRunning", true);
        s_active_sounds = json_int(message, "activeSounds", 0);
        soundpad_ui_set_locked(json_bool(message, "locked", soundpad_ui_is_locked()));
        app_update_led();
    } else if (strcmp(type, "lock") == 0) {
        soundpad_ui_set_locked(json_bool(message, "locked", false));
    }
}

static void app_connection_task(void *argument)
{
    while (true) {
        vTaskDelay(pdMS_TO_TICKS(1000));
        uint32_t now = (uint32_t)(esp_timer_get_time() / 1000ULL);
        uint32_t last_rx = serial_link_last_rx_ms();
        if (s_connected && (uint32_t)(now - last_rx) > CONNECTION_TIMEOUT_MS) {
            app_set_connected(false, NULL);
            s_active_sounds = 0;
        }
    }
}

void app_main(void)
{
    bsp_display_config_t display_config = BSP_DISPLAY_DEFAULT_CONFIG();
    display_config.buffer_height = 80;
    display_config.task_stack_size = 16 * 1024;
    display_config.enable_ppa_accel = true;
    if (!bsp_display_start_with_config(&display_config)) {
        return;
    }
    bsp_led_init();
    if (soundpad_ui_init() != ESP_OK) {
        return;
    }
    if (serial_link_start(app_handle_message) != ESP_OK) {
        soundpad_ui_set_connection(false, "串口初始化失败");
        return;
    }

    app_set_connected(false, NULL);
    serial_link_send_ready();
    xTaskCreate(app_connection_task, "soundpad_connection", 4096, NULL, 4, NULL);
}
