#pragma once

#include "cJSON.h"
#include "esp_err.h"
#include <stdbool.h>
#include <stdint.h>

typedef void (*serial_link_handler_t)(const cJSON *message);

esp_err_t serial_link_start(serial_link_handler_t handler);
bool serial_link_send(cJSON *message);
bool serial_link_send_event(const char *type, const char *key_id, int slot, bool armed);
bool serial_link_send_page_request(int page);
bool serial_link_send_simple(const char *type);
bool serial_link_send_lock(bool locked);
bool serial_link_send_ready(void);
bool serial_link_send_pong(void);
uint32_t serial_link_last_rx_ms(void);
