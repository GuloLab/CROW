//! Fenêtre d'export (REC-12) : ses contrôles suivent `ExportForm`, qui décide de tout.
use crate::{ui::{self, ExportList, ExportWindow}, windows::foreground};
use crow_core::log;
use crow_media::{cut::VideoCut, export_form::{Choice, ExportForm, FILMS, List, Number}, lost, options::VideoExportOptions, rules::{ExportError, VideoInfo}, system::export};
use slint::{ComponentHandle, ModelRc, SharedString, VecModel};
use std::{cell::{Cell, RefCell}, collections::HashMap, rc::Rc, sync::{Arc, atomic::{AtomicBool, Ordering::Relaxed}}, time::Duration};

const LISTS: [List; 8] = [List::Preset, List::Format, List::Size, List::Fps, List::Mode, List::Encoder, List::SoundRate, List::GifFps]; // rangs de video.slint

struct Window { ui: ExportWindow, form: RefCell<ExportForm>, cut: VideoCut, lists: RefCell<[(Vec<Choice>, usize); 8]>, weighing: RefCell<Arc<AtomicBool>>, left: Cell<bool> }

/// Les réglages choisis ; `None` si l'utilisateur renonce. `owner` : fenêtre bloquée d'ici là.
pub async fn choose(owner: isize, video: VideoInfo, cut: VideoCut, now: VideoExportOptions) -> Option<VideoExportOptions> {
    let ui = ui::make(ui::Style::default(), ExportWindow::new);
    ui::dress(&ui);
    let me = Rc::new(Window { form: RefCell::new(ExportForm::new(video, cut.kept_frames(), now)), ui, cut, lists: RefCell::default(), weighing: RefCell::default(), left: Cell::new(false) });
    let (reply, wait) = ui::answer();
    let reply = Rc::new(Cell::new(Some(reply)));
    let on = |act: fn(&Rc<Window>, usize, usize)| { let weak = Rc::downgrade(&me); move |a, b| if let Some(me) = weak.upgrade() { act(&me, a, b); } };
    let pick = on(|me, list, i| {
        let Some(i) = ({ let (all, now) = &me.lists.borrow()[list]; possible(all, *now, i) }) else { return }; // rendu avant que `after` ne refasse les listes
        me.after(|f| f.pick(LISTS[list], i));
    });
    me.ui.on_picked(move |list, i| pick(list as usize, i as usize));
    let set = on(|me, what, v| me.after(|f| { let o = f.options(); f.set(match what { 0 => VideoExportOptions { quality: v as i32, ..o }, 1 => VideoExportOptions { sound: v != 0, ..o }, _ => VideoExportOptions { gif_loop: v != 0, ..o } }) }));
    let set = Rc::new(set);
    let s = set.clone(); me.ui.on_graded(move |v| s(0, v as usize));
    let s = set.clone(); me.ui.on_sounded(move |v| s(1, v as usize));
    me.ui.on_looped(move |v| set(2, v as usize));
    let weak = Rc::downgrade(&me);
    me.ui.on_typed(move |n, text| if let Some(me) = weak.upgrade() { me.after(|f| f.typed(Number::ALL[n as usize], &text)); });
    let (r, weak) = (reply.clone(), me.ui.as_weak());
    me.ui.on_answered(move |yes| { if let Some(r) = r.take() { r.send(yes); }
        if let Some(ui) = weak.upgrade() { let _ = ui.hide(); } });
    me.ui.window().on_close_requested(move || { if let Some(r) = reply.take() { r.send(false); } slint::CloseRequestResponse::HideWindow });
    me.refresh();
    me.weigh();
    me.try_encoders();
    ui::open(&me.ui);
    me.ui.invoke_take_keys();
    if let Some(h) = ui::handle(&me.ui).await { foreground::own(h, owner); }
    let yes = wait.await.unwrap_or(false);
    foreground::free(owner);
    me.left.set(true);
    me.weighing.borrow().store(true, Relaxed);
    yes.then(|| me.form.borrow().options())
}

/// Les flèches sautent les choix impossibles.
fn possible(all: &[Choice], now: usize, i: usize) -> Option<usize> {
    let free = |i: &usize| all.get(*i).is_some_and(|c| c.1.is_none());
    if i < now { (0..=i).rev().find(free) } else { (i..all.len()).find(free) }
}

impl Window {
    /// `change` : vrai si la taille est à prévoir de nouveau.
    fn after(self: &Rc<Self>, change: impl FnOnce(&mut ExportForm) -> bool) {
        let again = change(&mut self.form.borrow_mut());
        self.refresh();
        if again { self.weigh(); }
    }

    fn refresh(&self) {
        let (ui, f) = (&self.ui, self.form.borrow());
        let o = f.options();
        for (i, list) in LISTS.into_iter().enumerate() {
            let now = f.choices(list);
            let before = &mut self.lists.borrow_mut()[i];
            if *before == now { continue; } // refaite pour rien, la liste ouverte reviendrait au début
            let all = |text: &dyn Fn(&Choice) -> SharedString| ModelRc::new(VecModel::from(now.0.iter().map(text).collect::<Vec<_>>()));
            let shown = ExportList { names: all(&|c| c.0.as_str().into()), why: all(&|c| c.1.as_deref().unwrap_or_default().into()), current: now.1 as i32 };
            match list {
                List::Preset => ui.set_preset(shown), List::Format => ui.set_format(shown), List::Size => ui.set_size(shown), List::Fps => ui.set_fps(shown),
                List::Mode => ui.set_mode(shown), List::Encoder => ui.set_encoder(shown), List::SoundRate => ui.set_sound_rate(shown), List::GifFps => ui.set_gif_fps(shown),
            }
            *before = now;
        }
        ui.set_film(o.is_film());
        ui.set_is_gif(f.is_used(Number::GifWidth));
        ui.set_free_width(f.is_used(Number::Width));
        ui.set_by_rate(f.is_used(Number::Megabits));
        ui.set_by_size(f.is_used(Number::Megabytes));
        let text = |now: SharedString, n: Number, set: &dyn Fn(SharedString)| if now != f.text(n) { set(f.text(n).into()); }; // remis tel quel, le texte perdrait son curseur
        text(ui.get_width_text(), Number::Width, &|t| ui.set_width_text(t));
        text(ui.get_rate_text(), Number::Megabits, &|t| ui.set_rate_text(t));
        text(ui.get_weight_text(), Number::Megabytes, &|t| ui.set_weight_text(t));
        text(ui.get_gif_width_text(), Number::GifWidth, &|t| ui.set_gif_width_text(t));
        ui.set_quality(o.quality as f32);
        ui.set_can_sound(f.video().has_sound);
        ui.set_sound(o.sound && f.video().has_sound);
        ui.set_has_sound(o.has_sound(f.video()));
        ui.set_loops(o.gif_loop);
        self.tell(&f);
    }
    fn tell(&self, f: &ExportForm) { self.ui.set_can_save(f.problem().is_none()); self.ui.set_about(f.about().into()); }

    /// Prévoit la taille ; un nouveau réglage interrompt le calcul en cours.
    fn weigh(self: &Rc<Self>) {
        let stop = Arc::new(AtomicBool::new(false));
        self.weighing.replace(stop.clone()).store(true, Relaxed);
        let ready = self.form.borrow_mut().weigh();
        self.tell(&self.form.borrow());
        if !ready { return; }
        let me = self.clone();
        ui::spawn(async move {
            ui::sleep(Duration::from_millis(300)).await; // le curseur glisse encore
            if stop.load(Relaxed) { return; }
            let (video, cut, o, s) = (me.form.borrow().video().clone(), me.cut.clone(), me.form.borrow().options(), stop.clone());
            let found = ui::job(move || export::estimate(&video, &cut, &o, &s)).await;
            if stop.load(Relaxed) { return; } // ces réglages ne sont déjà plus ceux de l'écran
            if let Err(ExportError::Failed(e)) = &found { log::error("Taille prévue d'un export", e); if lost::is_full(e) { return; } }
            me.form.borrow_mut().weighed(found);
            me.tell(&me.form.borrow());
        });
    }

    /// Un encodeur annoncé ne marche pas toujours : chacun écrit quelques images, à l'écart.
    fn try_encoders(self: &Rc<Self>) {
        let me = self.clone();
        ui::spawn(async move {
            let able = ui::job(|| FILMS.iter().flat_map(|f| [(*f, true), (*f, false)]).map(|k| (k, export::works(k.0, k.1))).collect::<HashMap<_, _>>()).await;
            if !me.left.get() { me.after(|f| f.tested(able)); }
        });
    }
}

#[cfg(test)]
mod tests {
    #[test]
    fn arrows_skip_what_cannot_be_chosen() {
        let all = [false, true, false, true].map(|blocked| (String::new(), blocked.then(String::new)));
        assert_eq!([(0, 1), (2, 1), (2, 3), (0, 2)].map(|(now, i)| super::possible(&all, now, i)), [Some(2), Some(0), None, Some(2)]);
    }
}
