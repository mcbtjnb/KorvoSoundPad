idf_component_register(
    SRCS "app_main.c" "serial_link.c" "soundpad_ui.c" "soundpad_font.c"
    INCLUDE_DIRS "."
    REQUIRES esp32_s31_korvo cjson mbedtls
    PRIV_REQUIRES esp_driver_uart esp_timer heap
)
