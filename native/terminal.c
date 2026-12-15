#include <ghostty/vt.h>
#include <stdlib.h>
#include <string.h>
#include <windows.h>

#define API __declspec(dllexport)

typedef struct {
    uint32_t foreground, background;
    uint32_t offset, length;
    uint16_t x, y, width, flags;
} Run;

typedef struct {
    const Run *runs;
    const uint16_t *rows;
    const uint8_t *text;
    uint32_t run_count, row_count;
    uint32_t background, foreground, cursor, cursor_text;
    int32_t cursor_x, cursor_y, cursor_style, full;
    Run cursor_cell;
} Frame;

typedef struct {
    GhosttyTerminal terminal;
    GhosttyKeyEncoder keys;
    GhosttyKeyEvent key;
    GhosttyMouseEncoder mouse;
    GhosttyMouseEvent pointer;
    GhosttySelectionGesture gesture;
    GhosttySelectionGestureEvent press, drag, release;
    GhosttySizeReportSize size;
    GhosttyBuffer output, notice;
    size_t notice_title;
    bool title_changed;
    bool dark;

    GhosttyRenderState state;
    GhosttyRenderStateRowIterator rows;
    GhosttyRenderStateRowCells cells;
    GhosttyBuffer text, runs, dirty;
    uint32_t selection_bg, selection_fg, cursor_text;
    uint32_t frame_bg, frame_fg;
} Session;

static bool reserve(GhosttyBuffer *buf, size_t size) {
    if (buf->cap >= size) return true;
    size_t capacity = size + size / 2 + 256;
    uint8_t *data = realloc(buf->ptr, capacity);
    if (!data) return false;
    buf->ptr = data;
    buf->cap = capacity;
    return true;
}

static bool append(GhosttyBuffer *buf, const void *data, size_t len) {
    if (!reserve(buf, buf->len + len)) return false;
    memcpy(buf->ptr + buf->len, data, len);
    buf->len += len;
    return true;
}

static void title_changed(GhosttyTerminal terminal, void *userdata) {
    ((Session *)userdata)->title_changed = true;
}

static void desktop_notification(GhosttyTerminal terminal, void *userdata,
                                 const GhosttyTerminalDesktopNotification *notification) {
    Session *s = userdata;
    GhosttyString title = notification->title, body = notification->body;
    if (!reserve(&s->notice, title.len + body.len)) return;
    if (title.len) memcpy(s->notice.ptr, title.ptr, title.len);
    if (body.len) memcpy(s->notice.ptr + title.len, body.ptr, body.len);
    s->notice.len = title.len + body.len;
    s->notice_title = title.len;
}

API int terminal_events(Session *s, GhosttyString *title, GhosttyString *heading, GhosttyString *body) {
    int events = 0;
    if (s->title_changed) {
        s->title_changed = false;
        if (!ghostty_terminal_get(s->terminal, GHOSTTY_TERMINAL_DATA_TITLE, title)) events |= 1;
    }
    if (s->notice.len) {
        *heading = (GhosttyString){ s->notice.ptr, s->notice_title };
        *body = (GhosttyString){ s->notice.ptr + s->notice_title, s->notice.len - s->notice_title };
        s->notice.len = 0;
        events |= 2;
    }
    return events;
}

static void write_pty(GhosttyTerminal terminal, void *userdata, const uint8_t *data, size_t len) {
    append(&((Session *)userdata)->output, data, len);
}

static bool query_size(GhosttyTerminal terminal, void *userdata, GhosttySizeReportSize *size) {
    *size = ((Session *)userdata)->size;
    return true;
}

static bool query_scheme(GhosttyTerminal terminal, void *userdata, GhosttyColorScheme *scheme) {
    *scheme = ((Session *)userdata)->dark ? GHOSTTY_COLOR_SCHEME_DARK : GHOSTTY_COLOR_SCHEME_LIGHT;
    return true;
}

API void terminal_free(Session *s) {
    ghostty_selection_gesture_event_free(s->release);
    ghostty_selection_gesture_event_free(s->drag);
    ghostty_selection_gesture_event_free(s->press);
    ghostty_selection_gesture_free(s->gesture, s->terminal);
    ghostty_mouse_event_free(s->pointer);
    ghostty_mouse_encoder_free(s->mouse);
    ghostty_key_event_free(s->key);
    ghostty_key_encoder_free(s->keys);
    ghostty_render_state_row_cells_free(s->cells);
    ghostty_render_state_row_iterator_free(s->rows);
    ghostty_render_state_free(s->state);
    ghostty_terminal_free(s->terminal);
    free(s->runs.ptr);
    free(s->dirty.ptr);
    free(s->text.ptr);
    free(s->output.ptr);
    free(s->notice.ptr);
    free(s);
}

API int terminal_resize(Session *s, uint16_t columns, uint16_t rows, uint32_t width, uint32_t height) {
    if (ghostty_terminal_resize(s->terminal, columns, rows, width, height) != GHOSTTY_SUCCESS) return 0;
    s->size = (GhosttySizeReportSize){ .columns = columns, .rows = rows, .cell_width = width, .cell_height = height };
    GhosttyMouseEncoderSize size = GHOSTTY_INIT_SIZED(GhosttyMouseEncoderSize);
    size.screen_width = columns * width;
    size.screen_height = rows * height;
    size.cell_width = width;
    size.cell_height = height;
    ghostty_mouse_encoder_set(s->mouse, GHOSTTY_MOUSE_ENCODER_OPT_SIZE, &size);
    return 1;
}

API Session *terminal_new(uint16_t columns, uint16_t rows, uint32_t width, uint32_t height) {
    Session *s = calloc(1, sizeof(Session));
    if (!s) return NULL;
    if (ghostty_terminal_new(NULL, &s->terminal, columns, rows) ||
        ghostty_render_state_new(NULL, &s->state) ||
        ghostty_render_state_row_iterator_new(NULL, &s->rows) ||
        ghostty_render_state_row_cells_new(NULL, &s->cells) ||
        ghostty_key_encoder_new(NULL, &s->keys) ||
        ghostty_key_event_new(NULL, &s->key) ||
        ghostty_mouse_encoder_new(NULL, &s->mouse) ||
        ghostty_mouse_event_new(NULL, &s->pointer) ||
        ghostty_selection_gesture_new(NULL, &s->gesture) ||
        ghostty_selection_gesture_event_new(NULL, &s->press, GHOSTTY_SELECTION_GESTURE_EVENT_TYPE_PRESS) ||
        ghostty_selection_gesture_event_new(NULL, &s->drag, GHOSTTY_SELECTION_GESTURE_EVENT_TYPE_DRAG) ||
        ghostty_selection_gesture_event_new(NULL, &s->release, GHOSTTY_SELECTION_GESTURE_EVENT_TYPE_RELEASE) ||
        !terminal_resize(s, columns, rows, width, height)) {
        terminal_free(s);
        return NULL;
    }
    size_t scrollback = 16 * 1024 * 1024;
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_SCROLLBACK_MAX_BYTES, &scrollback);
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_USERDATA, s);
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_WRITE_PTY, write_pty);
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_TITLE_CHANGED, title_changed);
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_DESKTOP_NOTIFICATION, desktop_notification);
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_SIZE, query_size);
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_COLOR_SCHEME, query_scheme);
    ghostty_mouse_encoder_set(s->mouse, GHOSTTY_MOUSE_ENCODER_OPT_TRACK_LAST_CELL, &(bool){true});
    return s;
}

static GhosttyColorRgb rgb(uint32_t color) {
    return (GhosttyColorRgb){ .r = color >> 16, .g = color >> 8, .b = color };
}

API void terminal_theme(Session *s, int dark, const uint32_t *palette) {
    s->dark = dark;
    GhosttyColorRgb colors[256], fg = rgb(palette[0]), bg = rgb(palette[1]);
    GhosttyColorRgb cursor = rgb(palette[18]);
    s->cursor_text = palette[19];
    s->selection_bg = palette[20];
    s->selection_fg = palette[21];
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_COLOR_CURSOR, &cursor);
    ghostty_color_palette_default(colors);
    for (int i = 0; i < 16; i++) colors[i] = rgb(palette[i + 2]);
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_COLOR_PALETTE, colors);
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_COLOR_FOREGROUND, &fg);
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_COLOR_BACKGROUND, &bg);
}

API void terminal_write(Session *s, const uint8_t *data, size_t len) {
    ghostty_terminal_vt_write(s->terminal, data, len);
}

API size_t terminal_output(Session *s, const uint8_t **data) {
    size_t len = s->output.len;
    *data = s->output.ptr;
    s->output.len = 0;
    return len;
}

static bool mode(Session *s, GhosttyMode mode) {
    GhosttyTerminalModeConfig config = { .mode = mode };
    ghostty_terminal_get(s->terminal, GHOSTTY_TERMINAL_DATA_MODE, &config);
    return config.value;
}

API void terminal_focus(Session *s, int focused) {
    if (!mode(s, GHOSTTY_MODE_FOCUS_EVENT)) return;
    uint8_t bytes[8];
    size_t len;
    if (!ghostty_focus_encode(focused ? GHOSTTY_FOCUS_GAINED : GHOSTTY_FOCUS_LOST, bytes, sizeof(bytes), &len))
        append(&s->output, bytes, len);
}

API void terminal_scroll(Session *s, int lines) {
    GhosttyTerminalScrollViewport scroll = {
        .tag = lines ? GHOSTTY_TERMINAL_SCROLL_VIEWPORT_DELTA : GHOSTTY_TERMINAL_SCROLL_VIEWPORT_BOTTOM,
        .value.delta = lines,
    };
    ghostty_terminal_scroll_viewport(s->terminal, scroll);
    if (!lines) ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_SELECTION, NULL);
}

API int terminal_paste_is_safe(const char *text, size_t len) {
    return ghostty_paste_is_safe(text, len);
}

static bool paste_read(void *userdata, GhosttyString mime, GhosttyWriter writer) {
    const GhosttyString *text = userdata;
    return writer.write(writer.userdata, text->ptr, text->len);
}

API void terminal_paste(Session *s, const uint8_t *text, size_t len) {
    static const char plain[] = "text/plain";
    GhosttyString contents = { text, len }, mime = { (const uint8_t *)plain, sizeof(plain) - 1 };
    GhosttyPaste paste = GHOSTTY_INIT_SIZED(GhosttyPaste);
    paste.location = GHOSTTY_CLIPBOARD_LOCATION_STANDARD;
    paste.source = GHOSTTY_PASTE_SOURCE_CLIPBOARD;
    paste.mimes = &mime;
    paste.mimes_len = 1;
    paste.reader.read = paste_read;
    paste.reader.userdata = &contents;
    paste.allow_unsafe = true;
    ghostty_terminal_paste(s->terminal, &paste, NULL);
}

static const uint8_t scan_keys[] = {
    [0x02] = GHOSTTY_KEY_DIGIT_1, [0x03] = GHOSTTY_KEY_DIGIT_2, [0x04] = GHOSTTY_KEY_DIGIT_3,
    [0x05] = GHOSTTY_KEY_DIGIT_4, [0x06] = GHOSTTY_KEY_DIGIT_5, [0x07] = GHOSTTY_KEY_DIGIT_6,
    [0x08] = GHOSTTY_KEY_DIGIT_7, [0x09] = GHOSTTY_KEY_DIGIT_8, [0x0A] = GHOSTTY_KEY_DIGIT_9,
    [0x0B] = GHOSTTY_KEY_DIGIT_0, [0x0C] = GHOSTTY_KEY_MINUS, [0x0D] = GHOSTTY_KEY_EQUAL,
    [0x10] = GHOSTTY_KEY_Q, [0x11] = GHOSTTY_KEY_W, [0x12] = GHOSTTY_KEY_E, [0x13] = GHOSTTY_KEY_R,
    [0x14] = GHOSTTY_KEY_T, [0x15] = GHOSTTY_KEY_Y, [0x16] = GHOSTTY_KEY_U, [0x17] = GHOSTTY_KEY_I,
    [0x18] = GHOSTTY_KEY_O, [0x19] = GHOSTTY_KEY_P, [0x1A] = GHOSTTY_KEY_BRACKET_LEFT,
    [0x1B] = GHOSTTY_KEY_BRACKET_RIGHT, [0x1E] = GHOSTTY_KEY_A, [0x1F] = GHOSTTY_KEY_S,
    [0x20] = GHOSTTY_KEY_D, [0x21] = GHOSTTY_KEY_F, [0x22] = GHOSTTY_KEY_G, [0x23] = GHOSTTY_KEY_H,
    [0x24] = GHOSTTY_KEY_J, [0x25] = GHOSTTY_KEY_K, [0x26] = GHOSTTY_KEY_L,
    [0x27] = GHOSTTY_KEY_SEMICOLON, [0x28] = GHOSTTY_KEY_QUOTE, [0x29] = GHOSTTY_KEY_BACKQUOTE,
    [0x2B] = GHOSTTY_KEY_BACKSLASH, [0x2C] = GHOSTTY_KEY_Z, [0x2D] = GHOSTTY_KEY_X,
    [0x2E] = GHOSTTY_KEY_C, [0x2F] = GHOSTTY_KEY_V, [0x30] = GHOSTTY_KEY_B, [0x31] = GHOSTTY_KEY_N,
    [0x32] = GHOSTTY_KEY_M, [0x33] = GHOSTTY_KEY_COMMA, [0x34] = GHOSTTY_KEY_PERIOD,
    [0x35] = GHOSTTY_KEY_SLASH, [0x39] = GHOSTTY_KEY_SPACE, [0x56] = GHOSTTY_KEY_INTL_BACKSLASH,
};

static GhosttyKey key_code(int vk, int scan, bool extended) {
    if (vk >= VK_F1 && vk <= VK_F24) return GHOSTTY_KEY_F1 + vk - VK_F1;
    if (vk >= VK_NUMPAD0 && vk <= VK_NUMPAD9) return GHOSTTY_KEY_NUMPAD_0 + vk - VK_NUMPAD0;
    switch (vk) {
        case VK_RETURN: return extended ? GHOSTTY_KEY_NUMPAD_ENTER : GHOSTTY_KEY_ENTER;
        case VK_ESCAPE: return GHOSTTY_KEY_ESCAPE;
        case VK_BACK: return GHOSTTY_KEY_BACKSPACE;
        case VK_TAB: return GHOSTTY_KEY_TAB;
        case VK_DELETE: return GHOSTTY_KEY_DELETE;
        case VK_INSERT: return GHOSTTY_KEY_INSERT;
        case VK_HOME: return GHOSTTY_KEY_HOME;
        case VK_END: return GHOSTTY_KEY_END;
        case VK_PRIOR: return GHOSTTY_KEY_PAGE_UP;
        case VK_NEXT: return GHOSTTY_KEY_PAGE_DOWN;
        case VK_LEFT: return GHOSTTY_KEY_ARROW_LEFT;
        case VK_RIGHT: return GHOSTTY_KEY_ARROW_RIGHT;
        case VK_UP: return GHOSTTY_KEY_ARROW_UP;
        case VK_DOWN: return GHOSTTY_KEY_ARROW_DOWN;
        case VK_CLEAR: return GHOSTTY_KEY_NUMPAD_BEGIN;
        case VK_MULTIPLY: return GHOSTTY_KEY_NUMPAD_MULTIPLY;
        case VK_ADD: return GHOSTTY_KEY_NUMPAD_ADD;
        case VK_SEPARATOR: return GHOSTTY_KEY_NUMPAD_SEPARATOR;
        case VK_SUBTRACT: return GHOSTTY_KEY_NUMPAD_SUBTRACT;
        case VK_DECIMAL: return GHOSTTY_KEY_NUMPAD_DECIMAL;
        case VK_DIVIDE: return GHOSTTY_KEY_NUMPAD_DIVIDE;
    }
    if (!extended && scan > 0 && scan < (int)sizeof(scan_keys)) return scan_keys[scan];
    return GHOSTTY_KEY_UNIDENTIFIED;
}

static uint32_t layout_char(int vk, int scan, bool shift) {
    BYTE state[256] = {0};
    if (shift) state[VK_SHIFT] = 0x80;
    WCHAR units[4];
    int count = ToUnicodeEx(vk, scan, state, units, 4, 4, GetKeyboardLayout(0));
    if (count == 1 && units[0] >= 0x20 && units[0] != 0x7F && (units[0] < 0xD800 || units[0] > 0xDFFF)) return units[0];
    if (count == 2 && units[0] >= 0xD800 && units[0] < 0xDC00 && units[1] >= 0xDC00 && units[1] <= 0xDFFF)
        return 0x10000 + ((units[0] - 0xD800) << 10) + (units[1] - 0xDC00);
    return 0;
}

static size_t utf8_encode(uint32_t c, uint8_t *out) {
    if (c < 0x80) { out[0] = c; return 1; }
    if (c < 0x800) { out[0] = 0xC0 | c >> 6; out[1] = 0x80 | (c & 0x3F); return 2; }
    if (c < 0x10000) { out[0] = 0xE0 | c >> 12; out[1] = 0x80 | (c >> 6 & 0x3F); out[2] = 0x80 | (c & 0x3F); return 3; }
    out[0] = 0xF0 | c >> 18; out[1] = 0x80 | (c >> 12 & 0x3F); out[2] = 0x80 | (c >> 6 & 0x3F); out[3] = 0x80 | (c & 0x3F);
    return 4;
}

API int terminal_key(Session *s, int vk, int scan, int extended, int mods, int action, const uint8_t *text, size_t len) {
    GhosttyKey key = key_code(vk, scan, extended);
    if (key == GHOSTTY_KEY_UNIDENTIFIED && !len) return 0;
    uint32_t unshifted = vk ? layout_char(vk, scan, false) : 0;
    uint8_t typed[4], plain[4];
    GhosttyMods consumed = 0;
    if (!len && action && (mods & (GHOSTTY_MODS_CTRL | GHOSTTY_MODS_ALT))) {
        uint32_t c = layout_char(vk, scan, mods & GHOSTTY_MODS_SHIFT);
        if (c) {
            text = typed;
            len = utf8_encode(c, typed);
        }
    }
    if (len && (mods & GHOSTTY_MODS_SHIFT) &&
        (len != utf8_encode(unshifted, plain) || memcmp(text, plain, len)))
        consumed = GHOSTTY_MODS_SHIFT;
    ghostty_key_encoder_set_from_terminal(s->keys, s->terminal);
    ghostty_key_event_set_action(s->key, action);
    ghostty_key_event_set_key(s->key, key);
    ghostty_key_event_set_mods(s->key, mods);
    ghostty_key_event_set_consumed_mods(s->key, consumed);
    ghostty_key_event_set_unshifted_codepoint(s->key, unshifted);
    ghostty_key_event_set_utf8(s->key, (GhosttyString){ .ptr = text, .len = len });
    if (!reserve(&s->output, s->output.len + len + 256)) return 0;
    size_t written = 0;
    GhosttyResult result = ghostty_key_encoder_encode(s->keys, s->key,
        s->output.ptr + s->output.len, s->output.cap - s->output.len, &written);
    ghostty_key_event_set_utf8(s->key, (GhosttyString){0});
    if (result || !written) return 0;
    // Legacy keypad encoding always sends '.', even when the layout's decimal key types ','.
    if (key == GHOSTTY_KEY_NUMPAD_DECIMAL && len && written == 1 && s->output.ptr[s->output.len] == '.') {
        memmove(s->output.ptr + s->output.len, text, len);
        written = len;
    }
    s->output.len += written;
    return 1;
}

API int terminal_mouse(Session *s, int action, int button, int mods, float x, float y) {
    bool tracking = false;
    ghostty_terminal_get(s->terminal, GHOSTTY_TERMINAL_DATA_MOUSE_TRACKING, &tracking);
    if (!tracking || (mods & GHOSTTY_MODS_SHIFT)) {
        if (button == GHOSTTY_MOUSE_BUTTON_FOUR || button == GHOSTTY_MOUSE_BUTTON_FIVE) {
            GhosttyTerminalScreen screen;
            ghostty_terminal_get(s->terminal, GHOSTTY_TERMINAL_DATA_ACTIVE_SCREEN, &screen);
            if (screen == GHOSTTY_TERMINAL_SCREEN_ALTERNATE && mode(s, GHOSTTY_MODE_MOUSE_ALTERNATE_SCROLL))
                return terminal_key(s, button == GHOSTTY_MOUSE_BUTTON_FOUR ? VK_UP : VK_DOWN, 0, 1, 0, GHOSTTY_KEY_ACTION_PRESS, NULL, 0);
        }
        return 0;
    }

    bool pressed = button != 0 && action != GHOSTTY_MOUSE_ACTION_RELEASE;
    ghostty_mouse_encoder_set_from_terminal(s->mouse, s->terminal);
    ghostty_mouse_encoder_set(s->mouse, GHOSTTY_MOUSE_ENCODER_OPT_ANY_BUTTON_PRESSED, &pressed);
    ghostty_mouse_event_set_action(s->pointer, action);
    if (button) ghostty_mouse_event_set_button(s->pointer, button);
    else ghostty_mouse_event_clear_button(s->pointer);
    ghostty_mouse_event_set_mods(s->pointer, mods);
    ghostty_mouse_event_set_position(s->pointer, (GhosttyMousePosition){ .x = x, .y = y });
    uint8_t bytes[128];
    size_t len;
    if (!ghostty_mouse_encoder_encode(s->mouse, s->pointer, bytes, sizeof(bytes), &len) && len)
        append(&s->output, bytes, len);
    return 1;
}

static bool cell_at(Session *s, float x, float y, GhosttyGridRef *ref) {
    GhosttyPoint point = { .tag = GHOSTTY_POINT_TAG_VIEWPORT, .value.coordinate = {
        .x = (uint16_t)(x / s->size.cell_width), .y = (uint32_t)(y / s->size.cell_height) } };
    return ghostty_terminal_grid_ref(s->terminal, point, ref) == GHOSTTY_SUCCESS;
}

static void select_gesture(Session *s, GhosttySelectionGestureEvent event) {
    GhosttySelection selection;
    bool selected = ghostty_selection_gesture_event(s->gesture, s->terminal, event, &selection) == GHOSTTY_SUCCESS;
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_SELECTION, selected ? &selection : NULL);
}

API void terminal_select_press(Session *s, float x, float y) {
    GhosttyGridRef ref;
    if (!cell_at(s, x, y, &ref)) return;
    GhosttySurfacePosition position = { x, y };
    uint64_t time = GetTickCount64() * 1000000, interval = (uint64_t)GetDoubleClickTime() * 1000000;
    double distance = s->size.cell_width;
    ghostty_selection_gesture_event_set(s->press, GHOSTTY_SELECTION_GESTURE_EVENT_OPT_REF, &ref);
    ghostty_selection_gesture_event_set(s->press, GHOSTTY_SELECTION_GESTURE_EVENT_OPT_POSITION, &position);
    ghostty_selection_gesture_event_set(s->press, GHOSTTY_SELECTION_GESTURE_EVENT_OPT_TIME_NS, &time);
    ghostty_selection_gesture_event_set(s->press, GHOSTTY_SELECTION_GESTURE_EVENT_OPT_REPEAT_INTERVAL_NS, &interval);
    ghostty_selection_gesture_event_set(s->press, GHOSTTY_SELECTION_GESTURE_EVENT_OPT_REPEAT_DISTANCE, &distance);
    select_gesture(s, s->press);
}

API void terminal_select_drag(Session *s, float x, float y) {
    GhosttyGridRef ref;
    if (!cell_at(s, x, y, &ref)) return;
    GhosttySurfacePosition position = { x, y };
    GhosttySelectionGestureGeometry geometry = {
        .columns = s->size.columns,
        .cell_width = s->size.cell_width,
        .screen_height = s->size.rows * s->size.cell_height,
    };
    ghostty_selection_gesture_event_set(s->drag, GHOSTTY_SELECTION_GESTURE_EVENT_OPT_REF, &ref);
    ghostty_selection_gesture_event_set(s->drag, GHOSTTY_SELECTION_GESTURE_EVENT_OPT_POSITION, &position);
    ghostty_selection_gesture_event_set(s->drag, GHOSTTY_SELECTION_GESTURE_EVENT_OPT_GEOMETRY, &geometry);
    select_gesture(s, s->drag);
}

API void terminal_select_release(Session *s) {
    ghostty_selection_gesture_event(s->gesture, s->terminal, s->release, NULL);
}

API int terminal_has_selection(Session *s) {
    GhosttySelection selection;
    return !ghostty_terminal_get(s->terminal, GHOSTTY_TERMINAL_DATA_SELECTION, &selection);
}

static size_t format(Session *s, const GhosttySelection *selection, uint8_t **data) {
    GhosttyFormatter formatter;
    if (ghostty_formatter_terminal_new(NULL, &formatter, s->terminal)) return 0;
    ghostty_formatter_set(formatter, GHOSTTY_FORMATTER_OPT_SELECTION, selection);
    ghostty_formatter_set(formatter, GHOSTTY_FORMATTER_OPT_TRIM, &(bool){true});
    ghostty_formatter_set(formatter, GHOSTTY_FORMATTER_OPT_UNWRAP, &(bool){true});
    size_t len = 0;
    if (ghostty_formatter_format_alloc(formatter, NULL, data, &len)) len = 0;
    ghostty_formatter_free(formatter);
    return len;
}

API size_t terminal_copy(Session *s, uint8_t **data) {
    GhosttySelection selection;
    if (ghostty_terminal_get(s->terminal, GHOSTTY_TERMINAL_DATA_SELECTION, &selection)) return 0;
    return format(s, &selection, data);
}

API size_t terminal_link(Session *s, float x, float y, uint8_t **data, int *hyperlink) {
    static const uint32_t boundaries[] = { ' ', '\t', '"', '\'', '`', '<', '>', 0x2502 };
    GhosttyTerminalSelectWordOptions word = GHOSTTY_INIT_SIZED(GhosttyTerminalSelectWordOptions);
    if (!cell_at(s, x, y, &word.ref)) return 0;
    size_t len = 0;
    *hyperlink = ghostty_grid_ref_hyperlink_uri(&word.ref, NULL, 0, &len) == GHOSTTY_OUT_OF_SPACE && len;
    if (*hyperlink) {
        *data = ghostty_alloc(NULL, len);
        if (!*data) return 0;
        if (!ghostty_grid_ref_hyperlink_uri(&word.ref, *data, len, &len)) return len;
        ghostty_free(NULL, *data, len);
        return 0;
    }
    word.boundary_codepoints = boundaries;
    word.boundary_codepoints_len = sizeof(boundaries) / sizeof(*boundaries);
    GhosttySelection selection;
    if (ghostty_terminal_select_word(s->terminal, &word, &selection)) return 0;
    return format(s, &selection, data);
}

API void terminal_text_free(uint8_t *data, size_t len) {
    ghostty_free(NULL, data, len);
}

static uint32_t color(GhosttyColorRgb value) {
    return (value.r << 16) | (value.g << 8) | value.b;
}

static bool append_cell(Session *s, Run *run) {
    if (!reserve(&s->text, s->text.len + 8)) return false;
    GhosttyBuffer out = { .ptr = s->text.ptr + s->text.len, .cap = s->text.cap - s->text.len };
    if (ghostty_render_state_row_cells_get(s->cells, GHOSTTY_RENDER_STATE_ROW_CELLS_DATA_GRAPHEMES_UTF8, &out) == GHOSTTY_OUT_OF_SPACE) {
        if (!reserve(&s->text, s->text.len + out.len)) return false;
        out.ptr = s->text.ptr + s->text.len;
        out.cap = s->text.cap - s->text.len;
        if (ghostty_render_state_row_cells_get(s->cells, GHOSTTY_RENDER_STATE_ROW_CELLS_DATA_GRAPHEMES_UTF8, &out))
            return false;
    }
    if (!out.len || (run->flags & GHOSTTY_STYLE_FLAG_INVISIBLE)) {
        out.ptr[0] = ' ';
        out.len = 1;
    }
    run->offset = s->text.len;
    run->length = out.len;
    s->text.len += out.len;
    return true;
}

static GhosttyCellWide cell_style(Session *s, GhosttyStyle *style) {
    GhosttyCell cell;
    GhosttyCellWide wide;
    ghostty_render_state_row_cells_get(s->cells, GHOSTTY_RENDER_STATE_ROW_CELLS_DATA_RAW, &cell);
    ghostty_cell_get(cell, GHOSTTY_CELL_DATA_WIDE, &wide);
    ghostty_render_state_row_cells_get(s->cells, GHOSTTY_RENDER_STATE_ROW_CELLS_DATA_STYLE, style);
    return wide;
}

static bool append_row(Session *s, uint16_t y, const GhosttyRenderStateColors *colors) {
    ghostty_render_state_row_get(s->rows, GHOSTTY_RENDER_STATE_ROW_DATA_CELLS, &s->cells);
    GhosttyRenderStateRowSelection selection = GHOSTTY_INIT_SIZED(GhosttyRenderStateRowSelection);
    bool selected = ghostty_render_state_row_get(s->rows, GHOSTTY_RENDER_STATE_ROW_DATA_SELECTION, &selection) == GHOSTTY_SUCCESS;
    bool mergeable = false;
    for (uint16_t x = 0; ghostty_render_state_row_cells_next(s->cells); x++) {
        GhosttyStyle style;
        GhosttyCellWide wide = cell_style(s, &style);
        if (wide == GHOSTTY_CELL_WIDE_SPACER_TAIL) continue;
        GhosttyColorRgb fg, bg;
        if (ghostty_render_state_row_cells_get(s->cells, GHOSTTY_RENDER_STATE_ROW_CELLS_DATA_FG_COLOR, &fg)) fg = colors->foreground;
        if (ghostty_render_state_row_cells_get(s->cells, GHOSTTY_RENDER_STATE_ROW_CELLS_DATA_BG_COLOR, &bg)) bg = colors->background;

        bool inverse = style.flags & GHOSTTY_STYLE_FLAG_INVERSE;
        Run run = {
            .x = x, .y = y, .width = wide == GHOSTTY_CELL_WIDE_WIDE ? 2 : 1,
            .foreground = color(inverse ? bg : fg),
            .background = color(inverse ? fg : bg),
            .flags = style.flags,
        };
        if (selected && x >= selection.start_x && x <= selection.end_x) {
            run.foreground = s->selection_fg;
            run.background = s->selection_bg;
        }
        if (!append_cell(s, &run)) return false;
        bool simple = run.width == 1 && run.length == 1;
        Run *previous = mergeable ? (Run *)(s->runs.ptr + s->runs.len) - 1 : NULL;
        if (simple && previous && run.foreground == previous->foreground &&
            run.background == previous->background && run.flags == previous->flags) {
            previous->width++;
            previous->length++;
        } else {
            if (!append(&s->runs, &run, sizeof(run))) return false;
            mergeable = simple;
        }
    }
    return true;
}

API int terminal_frame_begin(Session *s) {
    return ghostty_render_state_begin_update(s->state, s->terminal) == GHOSTTY_SUCCESS;
}

API void terminal_frame_invalidate(Session *s) {
    ghostty_render_state_set(s->state, GHOSTTY_RENDER_STATE_OPT_DIRTY, &(GhosttyRenderStateDirty){GHOSTTY_RENDER_STATE_DIRTY_FULL});
}

API int terminal_frame(Session *s, Frame *frame, int focused) {
    GhosttyRenderStateColors colors = GHOSTTY_INIT_SIZED(GhosttyRenderStateColors);
    GhosttyRenderStateCursor cursor = GHOSTTY_INIT_SIZED(GhosttyRenderStateCursor);
    if (ghostty_render_state_end_update(s->state) ||
        ghostty_render_state_get(s->state, GHOSTTY_RENDER_STATE_DATA_COLORS, &colors) ||
        ghostty_render_state_get(s->state, GHOSTTY_RENDER_STATE_DATA_CURSOR, &cursor)) return 0;
    // Default color and reverse video changes don't mark rows dirty.
    uint32_t background = color(colors.background), foreground = color(colors.foreground);
    if (background != s->frame_bg || foreground != s->frame_fg) {
        s->frame_bg = background;
        s->frame_fg = foreground;
        terminal_frame_invalidate(s);
    }
    GhosttyRenderStateDirty dirty;
    if (ghostty_render_state_get(s->state, GHOSTTY_RENDER_STATE_DATA_DIRTY, &dirty) ||
        ghostty_render_state_get(s->state, GHOSTTY_RENDER_STATE_DATA_ROW_ITERATOR, &s->rows)) return 0;
    bool shown = cursor.visible && cursor.viewport_has_value;
    *frame = (Frame){
        .background = background,
        .foreground = foreground,
        .cursor = color(colors.cursor_has_value ? colors.cursor : colors.foreground),
        .cursor_text = s->cursor_text,
        .cursor_x = shown ? cursor.viewport_x - (cursor.wide_tail ? 1 : 0) : 0,
        .cursor_y = shown ? cursor.viewport_y : 0,
        .cursor_style = shown ? (focused ? (int)cursor.visual_style : GHOSTTY_CURSOR_STYLE_BLOCK_HOLLOW) : -1,
        .full = dirty == GHOSTTY_RENDER_STATE_DIRTY_FULL,
    };
    s->text.len = s->runs.len = s->dirty.len = 0;
    for (uint16_t y; ghostty_render_state_row_iterator_next_dirty(s->rows, &y);) {
        if (!append(&s->dirty, &y, sizeof(y)) || !append_row(s, y, &colors)) return 0;
    }
    if (shown && !ghostty_render_state_get(s->state, GHOSTTY_RENDER_STATE_DATA_ROW_ITERATOR, &s->rows)) {
        int y = -1;
        while (y < frame->cursor_y && ghostty_render_state_row_iterator_next(s->rows)) y++;
        if (y == frame->cursor_y &&
            !ghostty_render_state_row_get(s->rows, GHOSTTY_RENDER_STATE_ROW_DATA_CELLS, &s->cells) &&
            !ghostty_render_state_row_cells_select(s->cells, frame->cursor_x)) {
            GhosttyStyle style;
            Run run = { .width = cell_style(s, &style) == GHOSTTY_CELL_WIDE_WIDE ? 2 : 1 };
            run.flags = style.flags;
            if (!append_cell(s, &run)) return 0;
            frame->cursor_cell = run;
        }
    }
    frame->runs = (const Run *)s->runs.ptr;
    frame->run_count = s->runs.len / sizeof(Run);
    frame->rows = (const uint16_t *)s->dirty.ptr;
    frame->row_count = s->dirty.len / sizeof(uint16_t);
    frame->text = s->text.ptr;
    ghostty_render_state_clean(s->state);
    return 1;
}
