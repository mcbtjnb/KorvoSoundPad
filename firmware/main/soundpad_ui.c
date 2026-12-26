#include "soundpad_ui.h"

#include "bsp/display.h"
#include "serial_link.h"
#include "esp_heap_caps.h"
#include "lvgl.h"
#include <stdio.h>
#include <string.h>

#define UI_KEY_WIDTH 146
#define UI_KEY_HEIGHT 102
#define UI_KEY_GAP_X 9
#define UI_KEY_GAP_Y 8
#define UI_GRID_X 17
#define UI_GRID_Y 66
#define UI_ID_CAPACITY 40
#define UI_LABEL_CAPACITY 64
#define UI_PAGE_COUNT_MAX 1000

LV_FONT_DECLARE(lv_font_soundpad_16);

typedef struct {
    char id[UI_ID_CAPACITY];
    char pressed_id[UI_ID_CAPACITY];
    char text[UI_LABEL_CAPACITY];
    uint32_t color;
    uint32_t text_color;
    uint32_t long_press_ms;
    bool confirmation;
    bool disabled;
    bool configured;
    bool pressed;
    bool armed;
    bool active;
    bool awaiting_confirmation;
    lv_timer_t *arm_timer;
    uint8_t *icon;
    lv_image_dsc_t icon_description;
    lv_obj_t *button;
    lv_obj_t *image;
    lv_obj_t *label;
} soundpad_key_t;

typedef struct {
    lv_obj_t *screen;
    lv_obj_t *title_label;
    lv_obj_t *status_label;
    lv_obj_t *page_label;
    lv_obj_t *lock_label;
    soundpad_key_t keys[SOUNDPAD_SLOTS];
    int page;
    int page_count;
    char page_name[48];
    char profile_name[48];
    bool locked;
    bool connected;
} soundpad_ui_t;

static soundpad_ui_t s_ui;

static lv_color_t ui_muted_color(void)
{
    return lv_color_hex(0x9AA7B8);
}

static int ui_slot_from_event(lv_event_t *event)
{
    return (int)(intptr_t)lv_event_get_user_data(event);
}

static void ui_apply_key_visual(int slot)
{
    soundpad_key_t *key = &s_ui.keys[slot];
    lv_color_t base = key->configured ? lv_color_hex(key->color) : lv_color_hex(0x202B3A);
    lv_obj_set_style_bg_color(key->button, base, 0);
    lv_obj_set_style_bg_color(key->button, base, LV_STATE_PRESSED);
    lv_obj_set_style_bg_opa(key->button, LV_OPA_90, LV_STATE_PRESSED);
    lv_obj_set_style_bg_color(key->button, lv_color_hex(0x171F2B), LV_STATE_DISABLED);
    lv_obj_set_style_text_color(key->label,
                                key->configured ? lv_color_hex(key->text_color) : ui_muted_color(), 0);

    if (key->active) {
        lv_obj_set_style_border_color(key->button, lv_color_hex(0x61A8FF), 0);
        lv_obj_set_style_border_width(key->button, 3, 0);
    } else if (key->awaiting_confirmation) {
        lv_obj_set_style_border_color(key->button, lv_color_hex(0xFFB047), 0);
        lv_obj_set_style_border_width(key->button, 3, 0);
    } else if (key->pressed && key->armed) {
        lv_obj_set_style_border_color(key->button, lv_color_hex(0x63D5B4), 0);
        lv_obj_set_style_border_width(key->button, 3, 0);
    } else {
        lv_obj_set_style_border_color(key->button, lv_color_hex(0x34445A), 0);
        lv_obj_set_style_border_width(key->button, 1, 0);
    }

    if (!key->pressed && (s_ui.locked || key->disabled || !key->configured)) {
        lv_obj_add_state(key->button, LV_STATE_DISABLED);
    } else {
        lv_obj_clear_state(key->button, LV_STATE_DISABLED);
    }
}

static void ui_arm_timer_callback(lv_timer_t *timer)
{
    int slot = (int)(intptr_t)lv_timer_get_user_data(timer);
    if (slot < 0 || slot >= SOUNDPAD_SLOTS) {
        return;
    }
    soundpad_key_t *key = &s_ui.keys[slot];
    key->arm_timer = NULL;
    if (!key->pressed || !key->configured || key->disabled || s_ui.locked) {
        return;
    }
    key->armed = true;
    ui_apply_key_visual(slot);
    serial_link_send_event("armed", key->pressed_id, slot, true);
}

static void ui_key_event_callback(lv_event_t *event)
{
    int slot = ui_slot_from_event(event);
    if (slot < 0 || slot >= SOUNDPAD_SLOTS) {
        return;
    }
    soundpad_key_t *key = &s_ui.keys[slot];
    lv_event_code_t code = lv_event_get_code(event);
    if (code == LV_EVENT_RELEASED || code == LV_EVENT_PRESS_LOST) {
        if (key->arm_timer) {
            lv_timer_delete(key->arm_timer);
            key->arm_timer = NULL;
        }
        bool was_pressed = key->pressed;
        bool was_armed = key->armed;
        char pressed_id[UI_ID_CAPACITY];
        memcpy(pressed_id, key->pressed_id, sizeof(pressed_id));
        key->pressed = false;
        key->armed = false;
        memset(key->pressed_id, 0, sizeof(key->pressed_id));
        if (was_pressed) {
            serial_link_send_event("up", pressed_id, slot, was_armed);
        }
        ui_apply_key_visual(slot);
        return;
    }

    if (!key->configured || key->disabled || s_ui.locked) {
        return;
    }
    if (code == LV_EVENT_PRESSED) {
        if (key->pressed) {
            return;
        }
        memcpy(key->pressed_id, key->id, sizeof(key->pressed_id));
        key->pressed = true;
        key->armed = key->long_press_ms == 0;
        if (key->long_press_ms > 0) {
            key->arm_timer = lv_timer_create(ui_arm_timer_callback, key->long_press_ms,
                                             (void *)(intptr_t)slot);
            if (key->arm_timer) {
                lv_timer_set_repeat_count(key->arm_timer, 1);
            }
        }
        serial_link_send_event("down", key->pressed_id, slot, key->armed);
    }
    ui_apply_key_visual(slot);
}

static void ui_page_event_callback(lv_event_t *event)
{
    int direction = (int)(intptr_t)lv_event_get_user_data(event);
    if (s_ui.page_count < 1 || s_ui.page_count > UI_PAGE_COUNT_MAX) {
        return;
    }
    int current = s_ui.page < 0 ? 0 : (s_ui.page >= s_ui.page_count ? s_ui.page_count - 1 : s_ui.page);
    int page = (current + direction + s_ui.page_count) % s_ui.page_count;
    serial_link_send_page_request(page);
}

static void ui_stop_event_callback(lv_event_t *event)
{
    serial_link_send_simple("stop_all");
}

static void ui_lock_event_callback(lv_event_t *event)
{
    soundpad_ui_set_locked(!s_ui.locked);
    serial_link_send_lock(s_ui.locked);
}

static lv_obj_t *ui_create_footer_button(lv_obj_t *parent, int x, int width,
                                         const char *text, lv_event_cb_t callback,
                                         void *user_data)
{
    lv_obj_t *button = lv_button_create(parent);
    lv_obj_set_pos(button, x, 8);
    lv_obj_set_size(button, width, 40);
    lv_obj_set_style_radius(button, 10, 0);
    lv_obj_set_style_bg_color(button, lv_color_hex(0x243247), 0);
    lv_obj_set_style_bg_color(button, lv_color_hex(0x314663), LV_STATE_PRESSED);
    lv_obj_set_style_border_width(button, 0, 0);
    lv_obj_add_event_cb(button, callback, LV_EVENT_CLICKED, user_data);
    lv_obj_t *label = lv_label_create(button);
    lv_label_set_text(label, text);
    lv_obj_center(label);
    return button;
}

static void ui_create_header(void)
{
    lv_obj_t *header = lv_obj_create(s_ui.screen);
    lv_obj_set_pos(header, 0, 0);
    lv_obj_set_size(header, 800, 56);
    lv_obj_set_style_radius(header, 0, 0);
    lv_obj_set_style_border_width(header, 0, 0);
    lv_obj_set_style_pad_all(header, 0, 0);
    lv_obj_set_style_bg_color(header, lv_color_hex(0x111B29), 0);
    lv_obj_set_scrollable(header, false);

    s_ui.title_label = lv_label_create(header);
    lv_obj_set_pos(s_ui.title_label, 17, 9);
    lv_obj_set_width(s_ui.title_label, 560);
    lv_label_set_long_mode(s_ui.title_label, LV_LABEL_LONG_DOT);
    lv_label_set_text(s_ui.title_label, "Korvo SoundPad");
    lv_obj_set_style_text_color(s_ui.title_label, lv_color_hex(0xF4F7FB), 0);

    s_ui.status_label = lv_label_create(header);
    lv_obj_set_pos(s_ui.status_label, 590, 9);
    lv_obj_set_width(s_ui.status_label, 193);
    lv_label_set_long_mode(s_ui.status_label, LV_LABEL_LONG_DOT);
    lv_obj_set_style_text_align(s_ui.status_label, LV_TEXT_ALIGN_RIGHT, 0);
    lv_obj_set_style_text_color(s_ui.status_label, ui_muted_color(), 0);
    lv_label_set_text(s_ui.status_label, "等待 Windows 连接");
}

static void ui_create_grid(void)
{
    for (int slot = 0; slot < SOUNDPAD_SLOTS; slot++) {
        soundpad_key_t *key = &s_ui.keys[slot];
        key->color = 0x26364A;
        key->text_color = 0xF4F7FB;

        int column = slot % 5;
        int row = slot / 5;
        key->button = lv_button_create(s_ui.screen);
        lv_obj_set_pos(key->button, UI_GRID_X + column * (UI_KEY_WIDTH + UI_KEY_GAP_X),
                       UI_GRID_Y + row * (UI_KEY_HEIGHT + UI_KEY_GAP_Y));
        lv_obj_set_size(key->button, UI_KEY_WIDTH, UI_KEY_HEIGHT);
        lv_obj_set_style_radius(key->button, 15, 0);
        lv_obj_set_style_shadow_width(key->button, 0, 0);
        lv_obj_set_style_pad_all(key->button, 5, 0);
        lv_obj_add_event_cb(key->button, ui_key_event_callback, LV_EVENT_PRESSED,
                            (void *)(intptr_t)slot);
        lv_obj_add_event_cb(key->button, ui_key_event_callback, LV_EVENT_RELEASED,
                            (void *)(intptr_t)slot);
        lv_obj_add_event_cb(key->button, ui_key_event_callback, LV_EVENT_PRESS_LOST,
                            (void *)(intptr_t)slot);

        key->image = lv_image_create(key->button);
        lv_obj_set_pos(key->image, 44, 4);
        lv_obj_set_hidden(key->image, true);

        key->label = lv_label_create(key->button);
        lv_obj_set_width(key->label, UI_KEY_WIDTH - 12);
        lv_label_set_long_mode(key->label, LV_LABEL_LONG_DOT);
        lv_obj_set_style_text_align(key->label, LV_TEXT_ALIGN_CENTER, 0);
        lv_obj_align(key->label, LV_ALIGN_CENTER, 0, 0);
        lv_label_set_text(key->label, "—");
        ui_apply_key_visual(slot);
    }
}

static void ui_create_footer(void)
{
    lv_obj_t *footer = lv_obj_create(s_ui.screen);
    lv_obj_set_pos(footer, 0, 408);
    lv_obj_set_size(footer, 800, 72);
    lv_obj_set_style_radius(footer, 0, 0);
    lv_obj_set_style_border_width(footer, 0, 0);
    lv_obj_set_style_pad_all(footer, 0, 0);
    lv_obj_set_style_bg_color(footer, lv_color_hex(0x111B29), 0);
    lv_obj_set_scrollable(footer, false);

    ui_create_footer_button(footer, 17, 82, "上一页", ui_page_event_callback,
                            (void *)(intptr_t)-1);
    ui_create_footer_button(footer, 108, 82, "下一页", ui_page_event_callback,
                            (void *)(intptr_t)1);

    s_ui.page_label = lv_label_create(footer);
    lv_obj_set_pos(s_ui.page_label, 205, 19);
    lv_obj_set_width(s_ui.page_label, 380);
    lv_obj_set_style_text_align(s_ui.page_label, LV_TEXT_ALIGN_CENTER, 0);
    lv_obj_set_style_text_color(s_ui.page_label, ui_muted_color(), 0);
    lv_label_set_text(s_ui.page_label, "1 / 1");

    ui_create_footer_button(footer, 596, 82, "停止", ui_stop_event_callback, NULL);
    lv_obj_t *lock_button = ui_create_footer_button(footer, 687, 96, "锁定",
                                                     ui_lock_event_callback, NULL);
    s_ui.lock_label = lv_obj_get_child(lock_button, 0);
}

esp_err_t soundpad_ui_init(void)
{
    memset(&s_ui, 0, sizeof(s_ui));
    s_ui.page_count = 1;
    if (!bsp_display_lock(-1)) {
        return ESP_ERR_TIMEOUT;
    }

    s_ui.screen = lv_obj_create(NULL);
    lv_obj_set_style_bg_color(s_ui.screen, lv_color_hex(0x0B1420), 0);
    lv_obj_set_style_text_font(s_ui.screen, &lv_font_soundpad_16, 0);
    lv_obj_set_style_text_color(s_ui.screen, lv_color_hex(0xF4F7FB), 0);
    ui_create_header();
    ui_create_grid();
    ui_create_footer();
    lv_screen_load(s_ui.screen);
    bsp_display_unlock();
    return ESP_OK;
}

void soundpad_ui_begin_page(int page, int page_count, const char *page_name, const char *profile_name)
{
    if (!bsp_display_lock(-1)) {
        return;
    }
    s_ui.page_count = page_count < 1 ? 1 : (page_count > UI_PAGE_COUNT_MAX ? UI_PAGE_COUNT_MAX : page_count);
    s_ui.page = page < 0 ? 0 : (page >= s_ui.page_count ? s_ui.page_count - 1 : page);
    snprintf(s_ui.page_name, sizeof(s_ui.page_name), "%s", page_name ? page_name : "");
    snprintf(s_ui.profile_name, sizeof(s_ui.profile_name), "%s", profile_name ? profile_name : "");
    lv_label_set_text_fmt(s_ui.title_label, "%s · %s", s_ui.profile_name, s_ui.page_name);
    lv_label_set_text_fmt(s_ui.page_label, "%d / %d", s_ui.page + 1, s_ui.page_count);

    for (int slot = 0; slot < SOUNDPAD_SLOTS; slot++) {
        soundpad_key_t *key = &s_ui.keys[slot];
        if (key->icon) {
            heap_caps_free(key->icon);
            key->icon = NULL;
        }
        memset(key->id, 0, sizeof(key->id));
        memset(key->text, 0, sizeof(key->text));
        key->configured = false;
        key->disabled = false;
        key->active = false;
        key->awaiting_confirmation = false;
        key->color = 0x26364A;
        key->text_color = 0xF4F7FB;
        lv_label_set_text(key->label, "—");
        lv_obj_set_hidden(key->image, true);
        lv_obj_align(key->label, LV_ALIGN_CENTER, 0, 0);
        ui_apply_key_visual(slot);
    }
    bsp_display_unlock();
}

void soundpad_ui_set_key(const soundpad_key_config_t *config)
{
    if (!config || config->slot < 0 || config->slot >= SOUNDPAD_SLOTS || !bsp_display_lock(-1)) {
        return;
    }
    int slot = config->slot;
    soundpad_key_t *key = &s_ui.keys[slot];
    snprintf(key->id, sizeof(key->id), "%s", config->id ? config->id : "");
    snprintf(key->text, sizeof(key->text), "%s", config->label ? config->label : "");
    key->color = config->color;
    key->text_color = config->text_color;
    key->long_press_ms = config->long_press_ms > 10000 ? 10000 : config->long_press_ms;
    key->confirmation = config->confirmation;
    key->disabled = config->disabled;
    key->configured = key->id[0] != '\0';
    key->active = false;
    key->awaiting_confirmation = false;
    lv_label_set_text(key->label, key->text);

    if (key->icon) {
        heap_caps_free(key->icon);
        key->icon = NULL;
    }
    if (config->icon) {
        key->icon = heap_caps_malloc(SOUNDPAD_ICON_BYTES, MALLOC_CAP_SPIRAM | MALLOC_CAP_8BIT);
        if (key->icon) {
            memcpy(key->icon, config->icon, SOUNDPAD_ICON_BYTES);
            key->icon_description = (lv_image_dsc_t){
                .header = {
                    .cf = LV_COLOR_FORMAT_RGB565,
                    .w = SOUNDPAD_ICON_WIDTH,
                    .h = SOUNDPAD_ICON_HEIGHT,
                },
                .data_size = SOUNDPAD_ICON_BYTES,
                .data = key->icon,
            };
            lv_image_set_src(key->image, &key->icon_description);
            lv_obj_set_hidden(key->image, false);
            lv_obj_align(key->label, LV_ALIGN_BOTTOM_MID, 0, -2);
        }
    }
    if (!key->icon) {
        lv_obj_set_hidden(key->image, true);
        lv_obj_align(key->label, LV_ALIGN_BOTTOM_MID, 0, -26);
    }
    ui_apply_key_visual(slot);
    bsp_display_unlock();
}

void soundpad_ui_end_page(void)
{
}

void soundpad_ui_set_connection(bool connected, const char *detail)
{
    if (!bsp_display_lock(-1)) {
        return;
    }
    s_ui.connected = connected;
    lv_label_set_text(s_ui.status_label,
                      detail ? detail : (connected ? "已连接" : "等待 Windows 连接"));
    lv_obj_set_style_text_color(s_ui.status_label,
                                connected ? lv_color_hex(0x63D5B4) : lv_color_hex(0xFFB047), 0);
    bsp_display_unlock();
}

void soundpad_ui_set_key_state(const char *key_id, bool active, bool awaiting_confirmation)
{
    if (!key_id || !bsp_display_lock(-1)) {
        return;
    }
    for (int slot = 0; slot < SOUNDPAD_SLOTS; slot++) {
        if (strcmp(s_ui.keys[slot].id, key_id) == 0) {
            s_ui.keys[slot].active = active;
            s_ui.keys[slot].awaiting_confirmation = awaiting_confirmation;
            ui_apply_key_visual(slot);
            break;
        }
    }
    bsp_display_unlock();
}

void soundpad_ui_set_locked(bool locked)
{
    if (!bsp_display_lock(-1)) {
        return;
    }
    s_ui.locked = locked;
    if (s_ui.lock_label) {
        lv_label_set_text(s_ui.lock_label, locked ? "解锁" : "锁定");
    }
    for (int slot = 0; slot < SOUNDPAD_SLOTS; slot++) {
        soundpad_key_t *key = &s_ui.keys[slot];
        if (locked) {
            if (key->arm_timer) {
                lv_timer_delete(key->arm_timer);
                key->arm_timer = NULL;
            }
            key->armed = false;
        }
        ui_apply_key_visual(slot);
    }
    bsp_display_unlock();
}

bool soundpad_ui_is_locked(void)
{
    return s_ui.locked;
}

int soundpad_ui_current_page(void)
{
    return s_ui.page;
}

int soundpad_ui_page_count(void)
{
    return s_ui.page_count;
}
