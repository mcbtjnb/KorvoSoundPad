#pragma once

#include "esp_err.h"
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#define SOUNDPAD_SLOTS 15
#define SOUNDPAD_ICON_WIDTH 48
#define SOUNDPAD_ICON_HEIGHT 48
#define SOUNDPAD_ICON_BYTES (SOUNDPAD_ICON_WIDTH * SOUNDPAD_ICON_HEIGHT * 2)

typedef struct {
    int slot;
    const char *id;
    const char *label;
    uint32_t color;
    uint32_t text_color;
    uint32_t long_press_ms;
    bool confirmation;
    bool disabled;
    const uint8_t *icon;
} soundpad_key_config_t;

esp_err_t soundpad_ui_init(void);
void soundpad_ui_begin_page(int page, int page_count, const char *page_name, const char *profile_name);
void soundpad_ui_set_key(const soundpad_key_config_t *config);
void soundpad_ui_end_page(void);
void soundpad_ui_set_connection(bool connected, const char *detail);
void soundpad_ui_set_key_state(const char *key_id, bool active, bool awaiting_confirmation);
void soundpad_ui_set_locked(bool locked);
bool soundpad_ui_is_locked(void);
int soundpad_ui_current_page(void);
int soundpad_ui_page_count(void);
