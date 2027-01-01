use crow_core::{annotation::*, document::Finish, geom::{pt, vec2}, json::{read, write}, *};
use std::collections::HashSet;

fn png(width: i32, height: i32) -> Vec<u8> { Bitmap::from_pixels(&vec![0xFFFF_FFFF; (width * height) as usize], width).to_png() }
fn style() -> Style { Style::filled(Color::argb(0x80, 0xFF, 0xB0, 0x01), 2.5, Color::WHITE) }
fn span(kind: impl FnOnce(Point, Point) -> Kind) -> Annotation { Annotation::new(kind(pt(1.0, 2.0), pt(3.0, 4.0)), style()) }
fn note(text: &str, change: impl FnOnce(&mut Kind)) -> Annotation { let mut a = Annotation::text(pt(5.0, 6.0), text, "Segoe UI", 24.0, style()); change(&mut a.kind); a }

fn all() -> Vec<Annotation> {
    let shape = |shape| span(|from, to| Kind::Shape { shape, from, to, start: None, end: None });
    let effect = |effect, strength| span(|from, to| Kind::Effect { effect, from, to, strength });
    vec![
        Annotation { style: Style { dash: Dash::Dotted, ..style() }, ..Annotation::arrow(pt(1.25, -2.0), pt(3.0, 4.0), style()) },
        shape(ShapeKind::Line),
        Annotation { style: Style { fill: None, ..style() }, ..shape(ShapeKind::Rectangle) },
        shape(ShapeKind::Ellipse),
        note("Éléphant œuvre ça\nligne « 2 » </script> 🐦", |_| {}),
        Annotation { style: Style { shadow: true, ..style() }, ..Annotation::step(pt(7.0, 8.0), 32.0, style()) },
        span(|from, to| Kind::Arrow { from, to, both: true, start: None, end: None }),
        shape(ShapeKind::Star),
        note("gras", |k| if let Kind::Text { bold, .. } = k { *bold = true }),
        note("penché", |k| if let Kind::Text { italic, .. } = k { *italic = true }),
        note("à droite", |k| if let Kind::Text { align, .. } = k { *align = TextAlign::Right }),
        note("bulle", |k| if let Kind::Text { balloon, .. } = k { *balloon = Some(Balloon { tail: pt(-7.0, 8.0), oval: true }) }),
        Annotation::stroke(true, &[pt(0.0, 0.0), pt(0.1, 1e-9), pt(1.0 / 3.0, 12345.678)], style()),
        Annotation { hidden: true, ..span(|from, to| Kind::Arrow { from, to, both: false, start: Some(Guid::new()), end: Some(Guid::new()) }) },
        Annotation { locked: true, ..span(|from, to| Kind::Stamp { stamp: StampKind::Bolt, from, to }) },
        span(|from, to| Kind::Lens { from, to, focus: pt(-5.0, 6.0), zoom: 2.5 }),
        effect(EffectKind::Spotlight, 60.0),
        Annotation::redaction(pt(9.0, 10.0), pt(11.0, 12.0), style()),
        effect(EffectKind::Blur, 8.0),
        effect(EffectKind::Pixelate, 12.0),
        Annotation { angle: -33.5, group: Some(Guid::new()), ..shape(ShapeKind::Diamond) },
        Annotation { angle: 90.0, ..span(|from, to| Kind::Picture { from, to, sha256: "cd34".into(), mirrored: true, png: Png::default() }) },
        span(|from, to| Kind::Patch { from, to, png: Png::new(png(2, 2)) }),
        span(|from, to| Kind::Pointer { from, to, png: Png::new(png(2, 2)) }),
    ]
}
fn plain() -> ImageRef { ImageRef { sha256: "ab12".into(), ..ImageRef::new(3440, 1440) } }
fn with(items: Vec<Annotation>) -> Document { Document { source: plain(), crop: PixelRect::new(10, 20, 300, 200), captured: Moment::new(2026, 12, 19, 1, 2, 3), ..Document::sized(3440, 1440, items) } }
fn text(d: &Document) -> String { String::from_utf8(write(d).unwrap()).unwrap() }
fn is_damaged(json: &str) -> bool { matches!(read(json.as_bytes()), Err(Fault::Damaged(_))) }

#[test]
fn every_type_survives_a_round_trip() {
    let d = Document { source: ImageRef { turns: 3, mirrored: true, ..plain() }, ..with(all()) };
    assert_eq!(all().iter().map(|a| std::mem::discriminant(&a.kind)).collect::<HashSet<_>>().len(), 12); // un type ajouté au modèle doit l'être aussi dans cet essai
    assert_eq!(read(&write(&d).unwrap()).unwrap(), d);
}

/// Le format est un engagement : les projets de l'utilisateur en dépendent. Le changer impose une nouvelle version.
#[test]
fn format_is_stable() {
    let line = Annotation { id: Guid::default(), ..all().swap_remove(1) };
    assert_eq!(text(&with(vec![line])), r##"{"source":{"sha256":"ab12","width":3440,"height":1440},"crop":{"x":10,"y":20,"width":300,"height":200},"items":[{"type":"shape","kind":"line","from":{"x":1,"y":2},"to":{"x":3,"y":4},"id":"00000000-0000-0000-0000-000000000000","style":{"color":"#80FFB001","thickness":2.5,"fill":"#FFFFFFFF"}}],"formatVersion":1,"captured":"2026-12-19T01:02:03"}"##);
}

/// Sans ce qui est nouveau, un projet reste lisible par un CROW plus ancien.
#[test]
fn version_is_the_oldest_that_can_read_it() {
    let a = all();
    let last = |n: usize| a[a.len() - n].clone();
    let mut sets = vec![vec![a[1].clone()], vec![a[1].clone(), last(1)], vec![a[0].clone(), last(1)], vec![a[1].clone(), last(2)], vec![last(3)], vec![Annotation { group: None, ..last(4) }], vec![Annotation { angle: 0.0, ..last(4) }]];
    sets.extend(a[5..12].iter().chain(&a[13..17]).map(|i| vec![a[1].clone(), i.clone()]));
    let versions: Vec<i32> = sets.into_iter().map(|items| read(&write(&with(items)).unwrap()).unwrap().format_version()).collect();
    assert_eq!(versions, [1, 2, 3, 5, 6, 6, 6, 4, 4, 4, 4, 4, 4, 4, 7, 7, 7, 7]);
    let turned = |turns, mirrored| Document { source: ImageRef { turns, mirrored, ..plain() }, ..with(vec![]) }.format_version();
    assert_eq!((turned(1, false), turned(0, true)), (6, 6));
}

#[test]
fn nonsense_is_refused() {
    let small = |a: Annotation| Document::sized(10, 10, vec![a]);
    let source = |s: ImageRef| Document { crop: PixelRect::new(0, 0, 10, 10), source: s, ..Document::sized(10, 10, vec![]) };
    let cuts = |c: Vec<Cut>| source(ImageRef { cuts: Some(c), ..ImageRef::new(50, 40) });
    let finish = |border, scale| Document { finish: Some(Finish { border, scale, ..Finish::NONE }), ..Document::sized(50, 40, vec![]) };
    let lens = |focus, zoom| small(span(|from, to| Kind::Lens { from, to, focus, zoom }));
    let a = all();
    for (i, bad) in [
        small(Annotation { angle: 45.0, ..Annotation::redaction(pt(0.0, 0.0), pt(5.0, 5.0), style()) }),
        small(Annotation { angle: 45.0, ..Annotation::stroke(false, &[pt(0.0, 0.0), pt(1.0, 1.0), pt(2.0, 0.0)], style()) }),
        small(Annotation { angle: 1e9, ..a[a.len() - 4].clone() }),
        source(ImageRef { turns: 4, ..ImageRef::new(10, 10) }),
        small(Annotation::new(Kind::Patch { from: pt(0.0, 0.0), to: pt(10.0, 10.0), png: Png::new(png(40, 40)) }, style())), // plus grande que l'image
        small(note("", |k| if let Kind::Text { balloon, .. } = k { *balloon = Some(Balloon { tail: pt(1e300, 0.0), oval: false }) })),
        small(Annotation::stroke(false, &[], style())),
        cuts(vec![Cut { rows: true, at: 41, size: 5 }]), cuts(vec![Cut { rows: true, at: 0, size: -5 }]), cuts(vec![Cut { rows: true, at: 0, size: 100_000 }; 11]),
        source(ImageRef::new(2_000_000_000, 2_000_000_000)), source(ImageRef::new(20_000, 20_000)),
        finish(5000, 1.0), finish(0, 1000.0),
        Document { tags: Some(vec![]), ..Document::sized(50, 40, vec![]) }, Document { tags: Some(vec!["a".repeat(500)]), ..Document::sized(50, 40, vec![]) },
        Document { guide: Some(GuideStep { id: Guid::new(), title: String::new(), number: 0, text: String::new() }), ..Document::sized(50, 40, vec![]) },
        lens(pt(1e300, 0.0), 2.0), lens(pt(5.0, 5.0), 1e9),
        small(Annotation::new(Kind::Pointer { from: pt(0.0, 0.0), to: pt(1.0, 1.0), png: Png::new(png(600, 1)) }, style())),
        with(vec![a[0].clone(), a[0].clone()]), // deux fois le même identifiant
    ].into_iter().enumerate() {
        assert!(is_damaged(&text(&bad)), "cas {i}");
    }
}

#[test]
fn damaged_document_is_refused() {
    let good = text(&with(vec![Annotation { style: style(), ..all().swap_remove(0) }]));
    read(good.as_bytes()).unwrap();
    for (from, to) in [
        (r#""type":"arrow""#, r#""type":"hologram""#), (r#""type":"arrow","#, ""), (r#""thickness":2.5"#, r#""thickness":1e999"#), (r#""thickness":2.5"#, r#""thickness":-1"#),
        (r#""thickness":2.5"#, r#""thickness":2.5,"glow":1"#), (r#""thickness":2.5,"#, ""), (r##","fill":"#FFFFFFFF""##, ""), ("#80FFB001", "sc#1,1,1,1"), (r#""from":{"x":1.25,"y":-2}"#, r#""from":null"#),
        (r#""crop":{"x":10"#, r#""crop":{"x":4000"#), (r#""crop":{"x":10,"y":20,"width":300,"height":200}"#, r#""crop":{"x":2147483647,"y":2147483647,"width":30000,"height":30000}"#), (r#""items":["#, r#""items":[null,"#), (r#""formatVersion":1"#, r#""formatVersion":0"#), (r#""formatVersion":1"#, r#""formatVersion":"1""#),
        (r#""captured":"2026-12-19T01:02:03"}"#, ""), (r#""captured":"#, r#""surprise":1,"captured":"#),
    ] {
        assert!(good.contains(from), "{from}");
        assert!(is_damaged(&good.replace(from, to)), "{from} → {to}");
    }
    for json in ["", "null", "[]", "{}"] { assert!(is_damaged(json)); }
}

#[test]
fn newer_version_is_told_apart_from_damage() { assert!(matches!(read(br#"{"formatVersion":99,"items":"autre chose"}"#), Err(Fault::Newer))); }

#[test]
fn a_file_whose_output_is_too_large_is_reduced_not_refused() {
    for (width, height, border, scale) in [(1920, 7000, 0, 4.0), (20000, 9990, 200, 1.0)] {
        let d = read(&write(&Document { finish: Some(Finish { border, scale, ..Finish::NONE }), ..Document::sized(width, height, vec![]) }).unwrap()).unwrap();
        let (w, h) = d.size();
        assert!((1..=document::MAX_PIXELS).contains(&(w as i64 * h as i64)) && d.finish.unwrap().border == border && d.finish.unwrap().scale > 0.9);
    }
}

#[test]
fn dates_keep_every_digit() {
    for date in ["2026-12-19T01:02:03", "2026-12-19T01:02:03.1234567+01:00", "2024-02-29T23:59:59.5Z", "0001-01-01T00:00:00", "1969-12-31T23:59:59.25-03:30"] {
        let m: Moment = date.parse().unwrap();
        assert_eq!(m.to_string(), date.replace('Z', "+00:00"));
    }
    for bad in ["", "2026-02-30T00:00:00", "2026-13-01", "2026-12-19 01:02:03", "2026-12-19T24:00:00", "2026-12-19T01:02:03+1:00", "2026-12-19T01:02:03.", "é026-12-19"] { assert!(bad.parse::<Moment>().is_err(), "{bad}"); }
    let m: Moment = "2026-12-19T01:02:03+01:00".parse().unwrap();
    assert_eq!((m.date(), m.time(), m.weekday(), m.unix()), ((2026, 12, 19), (1, 2, 3), 5, 1_797_638_523));
    assert!(m < "2026-12-19T00:30:00Z".parse().unwrap());
}

#[test]
fn rectangles_follow_the_rules_of_the_first_version() {
    let r = Rect::new(0.0, 0.0, 10.0, 10.0);
    assert!(r.contains(pt(10.0, 10.0)) && !Rect::EMPTY.contains(pt(0.0, 0.0)) && Rect::EMPTY.is_empty() && !Rect::new(1.0, 1.0, 0.0, 0.0).is_empty());
    assert_eq!((r.intersect(Rect::new(20.0, 0.0, 5.0, 5.0)), r.union(Rect::EMPTY), Rect::EMPTY.union(r)), (Rect::EMPTY, r, r));
    assert_eq!(r.intersect(Rect::new(10.0, 0.0, 5.0, 5.0)), Rect::new(10.0, 0.0, 0.0, 5.0)); // bord commun
    assert_eq!((r.inflated(-6.0, 0.0), r.inflated(1.0, 2.0)), (Rect::EMPTY, Rect::new(-1.0, -2.0, 12.0, 14.0)));
    let p = pt(1.0, 0.0).turned(pt(0.0, 0.0), 90.0);
    assert!((p - pt(0.0, 1.0)).length() < 1e-12 && vec2(3.0, 4.0).length() == 5.0);
}

#[test]
fn a_filled_zone_covers_what_was_clicked() {
    let mut pixels = vec![0xFF10_2030u32; 20 * 10];
    for y in 2..6 { for x in 3..9 { pixels[y * 20 + x] = 0xFFC0_4040 + (x as u32 % 3); } } // presque uni
    let image = Bitmap::from_pixels(&pixels, 20);
    let zone = patch::around(&image, pt(4.5, 3.2), style()).unwrap();
    let (from, to) = zone.span().unwrap();
    assert_eq!((from, to), (pt(3.0, 2.0), pt(9.0, 6.0)));
    let Kind::Patch { png, .. } = &zone.kind else { panic!() };
    let mask = patch::Mask::of(png, 20, 10).unwrap();
    let frame = Rect::between(from, to);
    assert!(mask.covers(frame, pt(8.9, 5.9)) && !mask.covers(frame, pt(9.5, 3.0)) && patch::around(&image, pt(20.0, 0.0), style()).is_none());
    assert_eq!((mask.turned(false).width, mask.turned(true).height, mask.without(frame, true, 3, 2).unwrap().height), (4, 4, 2));
    assert!(mask.without(frame, true, 7, 2).is_none());
}

#[test]
fn identifiers_are_random_version_4() {
    let ids: HashSet<Guid> = (0..1000).map(|_| Guid::new()).collect();
    assert!(ids.len() == 1000 && ids.iter().all(|i| { let s = i.to_string(); &s[14..15] == "4" && "89ab".contains(&s[19..20]) && s.parse() == Ok(*i) }));
    assert!("{00000000-0000-0000-0000-000000000000}".parse::<Guid>().is_err());
}
