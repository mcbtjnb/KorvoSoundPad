#include "serial_link.h"

#include "driver/uart.h"
#include "esp_heap_caps.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/semphr.h"
#include "freertos/task.h"
#include <stdio.h>
#include <string.h>

#define SERIAL_UART UART_NUM_0
#define SERIAL_BAUD_RATE 921600
#define SERIAL_RX_BUFFER_SIZE (32 * 1024)
#define SERIAL_TX_BUFFER_SIZE (8 * 1024)
#define SERIAL_LINE_CAPACITY (16 * 1024)
#define SERIAL_TASK_STACK_SIZE 8192
#define SERIAL_JSON_MAX_DEPTH 16

static bool serial_link_prescan_json(const char *line, size_t length)
{
    char closing[SERIAL_JSON_MAX_DEPTH];
    size_t depth = 0;
    bool in_string = false;
    bool escaped = false;

    for (size_t i = 0; i < length; i++) {
        char c = line[i];
        if (c == '\0') {
            return false;
        }
        if (in_string) {
            if (escaped) {
                escaped = false;
            } else if (c == '\\') {
                escaped = true;
            } else if (c == '"') {
                in_string = false;
            }
            continue;
        }
        if (c == '"') {
            in_string = true;
        } else if (c == '{' || c == '[') {
            if (depth >= SERIAL_JSON_MAX_DEPTH) {
                return false;
            }
            closing[depth++] = (c == '{') ? '}' : ']';
        } else if (c == '}' || c == ']') {
            if (depth == 0 || closing[depth - 1] != c) {
                return false;
            }
            depth--;
        }
    }
    return !in_string && !escaped && depth == 0;
}

static serial_link_handler_t s_handler;
static SemaphoreHandle_t s_tx_lock;
static volatile uint32_t s_last_rx_ms;

static bool serial_link_write(cJSON *message)
{
    if (!message || !s_tx_lock) {
        cJSON_Delete(message);
        return false;
    }

    char *json = cJSON_PrintUnformatted(message);
    cJSON_Delete(message);
    if (!json) {
        return false;
    }

    bool ok = false;
    if (xSemaphoreTake(s_tx_lock, pdMS_TO_TICKS(1000)) == pdTRUE) {
        size_t length = strlen(json);
        int written = uart_write_bytes(SERIAL_UART, json, length);
        if (written == (int)length) {
            written = uart_write_bytes(SERIAL_UART, "\n", 1);
            ok = written == 1;
        }
        xSemaphoreGive(s_tx_lock);
    }

    cJSON_free(json);
    return ok;
}

static void serial_link_rx_task(void *argument)
{
    char *line = heap_caps_malloc(SERIAL_LINE_CAPACITY + 1, MALLOC_CAP_8BIT);
    if (!line) {
        vTaskDelete(NULL);
        return;
    }

    size_t length = 0;
    bool discarding = false;
    while (true) {
        uint8_t byte;
        int count = uart_read_bytes(SERIAL_UART, &byte, 1, portMAX_DELAY);
        if (count != 1) {
            continue;
        }

        if (byte == '\n') {
            if (!discarding && length > 0) {
                if (line[length - 1] == '\r') {
                    length--;
                }
                line[length] = '\0';
                cJSON *message = NULL;
                if (serial_link_prescan_json(line, length)) {
                    message = cJSON_ParseWithLengthOpts(line, length + 1, NULL, 1);
                }
                if (message) {
                    cJSON *type = cJSON_GetObjectItemCaseSensitive(message, "type");
                    if (cJSON_IsObject(message) && cJSON_IsString(type) &&
                        type->valuestring && type->valuestring[0] != '\0') {
                        s_last_rx_ms = (uint32_t)(esp_timer_get_time() / 1000ULL);
                        if (s_handler) {
                            s_handler(message);
                        }
                    }
                    cJSON_Delete(message);
                }
            }
            length = 0;
            discarding = false;
            continue;
        }

        if (discarding) {
            continue;
        }
        if (length >= SERIAL_LINE_CAPACITY) {
            length = 0;
            discarding = true;
            continue;
        }
        line[length++] = (char)byte;
    }
}

esp_err_t serial_link_start(serial_link_handler_t handler)
{
    s_handler = handler;
    s_tx_lock = xSemaphoreCreateMutex();
    if (!s_tx_lock) {
        return ESP_ERR_NO_MEM;
    }

    uart_config_t config = {
        .baud_rate = SERIAL_BAUD_RATE,
        .data_bits = UART_DATA_8_BITS,
        .parity = UART_PARITY_DISABLE,
        .stop_bits = UART_STOP_BITS_1,
        .flow_ctrl = UART_HW_FLOWCTRL_DISABLE,
        .source_clk = UART_SCLK_DEFAULT,
    };
    esp_err_t result = uart_param_config(SERIAL_UART, &config);
    if (result != ESP_OK) {
        return result;
    }
    result = uart_set_pin(SERIAL_UART, 58, 59, UART_PIN_NO_CHANGE, UART_PIN_NO_CHANGE);
    if (result != ESP_OK) {
        return result;
    }
    result = uart_driver_install(SERIAL_UART, SERIAL_RX_BUFFER_SIZE, SERIAL_TX_BUFFER_SIZE,
                                 0, NULL, 0);
    if (result != ESP_OK && result != ESP_ERR_INVALID_STATE) {
        return result;
    }

    s_last_rx_ms = (uint32_t)(esp_timer_get_time() / 1000ULL);
    BaseType_t created = xTaskCreate(serial_link_rx_task, "soundpad_serial",
                                     SERIAL_TASK_STACK_SIZE, NULL, 10, NULL);
    return created == pdPASS ? ESP_OK : ESP_ERR_NO_MEM;
}

bool serial_link_send(cJSON *message)
{
    return serial_link_write(message);
}

bool serial_link_send_event(const char *type, const char *key_id, int slot, bool armed)
{
    cJSON *message = cJSON_CreateObject();
    if (!message) {
        return false;
    }
    cJSON_AddStringToObject(message, "type", "key");
    cJSON_AddStringToObject(message, "event", type);
    cJSON_AddStringToObject(message, "id", key_id ? key_id : "");
    cJSON_AddNumberToObject(message, "slot", slot);
    cJSON_AddBoolToObject(message, "armed", armed);
    return serial_link_write(message);
}

bool serial_link_send_page_request(int page)
{
    cJSON *message = cJSON_CreateObject();
    if (!message) {
        return false;
    }
    cJSON_AddStringToObject(message, "type", "page_request");
    cJSON_AddNumberToObject(message, "page", page);
    return serial_link_write(message);
}

bool serial_link_send_simple(const char *type)
{
    cJSON *message = cJSON_CreateObject();
    if (!message) {
        return false;
    }
    cJSON_AddStringToObject(message, "type", type);
    return serial_link_write(message);
}

bool serial_link_send_lock(bool locked)
{
    cJSON *message = cJSON_CreateObject();
    if (!message) {
        return false;
    }
    cJSON_AddStringToObject(message, "type", "lock_changed");
    cJSON_AddBoolToObject(message, "locked", locked);
    return serial_link_write(message);
}

bool serial_link_send_ready(void)
{
    cJSON *message = cJSON_CreateObject();
    if (!message) {
        return false;
    }
    cJSON_AddStringToObject(message, "type", "ready");
    cJSON_AddNumberToObject(message, "protocol", 1);
    cJSON_AddStringToObject(message, "firmware", "1.1.0");
    cJSON_AddStringToObject(message, "board", "ESP32-S31-Korvo-1");
    cJSON_AddNumberToObject(message, "slots", 15);
    return serial_link_write(message);
}

bool serial_link_send_pong(void)
{
    return serial_link_send_simple("pong");
}

uint32_t serial_link_last_rx_ms(void)
{
    return s_last_rx_ms;
}
