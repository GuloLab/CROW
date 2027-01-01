use crow_core::color_code;

#[test]
fn code_is_read_or_refused() {
    for (text, expected) in [("#1E73E8", Some("#1E73E8")), (" 1e73e8 ", Some("#1E73E8")), ("#1E73E", None), ("#1E73E8FF", None), ("#+1E73E", None), ("rouge!", None), ("", None)] {
        assert_eq!(color_code::parse(text).map(color_code::of).as_deref(), expected, "{text}");
    }
}

#[test]
fn spectrum_gives_the_shown_color() {
    for (x, y, expected) in [(0.0, 0.5, "#FF0000"), (1.0 / 3.0, 0.5, "#00FF00"), (2.0 / 3.0, 0.5, "#0000FF"), (0.5, 0.25, "#80FFFF"), (0.5, 0.75, "#008080"), (0.3, -5.0, "#FFFFFF"), (9.0, 9.0, "#000000")] {
        assert_eq!(color_code::of(color_code::at(x, y)), expected);
    }
}
