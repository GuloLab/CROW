//! Expressions régulières du C#, réduites à ce que `sensitive` emploie : mêmes motifs, mêmes retours en arrière, sans dépendance de plus.

/// Un caractère.
#[derive(Clone, Copy)]
enum Char { Between(char, char), Letter, Digit, Word, Space, NotSpace, Any }

enum Node {
    One(Vec<Char>),
    /// Branches d'un groupe, et sa place parmi les groupes retenus.
    Group(Vec<Vec<Node>>, Option<usize>),
    Repeat(Box<Node>, usize, usize),
    /// Le même texte que ce groupe.
    Again(usize),
    /// Pas de tel caractère juste avant, ou juste après.
    NotBefore(Vec<Char>),
    NotAfter(Vec<Char>),
    WordEdge,
    Start,
    End,
}

pub struct Pattern { all: Vec<Node>, any_case: bool }

/// Chiffres de toutes les écritures, comme `\d` du C# : chaque suite de dix, par son zéro.
const ZEROS: [u32; 37] = [
    0x0030, 0x0660, 0x06F0, 0x07C0, 0x0966, 0x09E6, 0x0A66, 0x0AE6, 0x0B66, 0x0BE6, 0x0C66, 0x0CE6, 0x0D66, 0x0DE6, 0x0E50, 0x0ED0, 0x0F20, 0x1040, 0x1090, 0x17E0, 0x1810, 0x1946, 0x19D0, 0x1A80, 0x1A90, 0x1B50, 0x1BB0, 0x1C40, 0x1C50, 0xA620, 0xA8D0, 0xA900, 0xA9D0, 0xA9F0, 0xAA50, 0xABF0, 0xFF10,
];
fn is_digit(c: char) -> bool { c.is_ascii_digit() || !c.is_ascii() && ZEROS.iter().any(|zero| (c as u32).wrapping_sub(*zero) < 10) }
fn is_word(c: char) -> bool { c.is_alphabetic() || c == '_' || is_digit(c) }

impl Char {
    fn has(self, c: char) -> bool {
        match self { Char::Between(a, b) => (a..=b).contains(&c), Char::Letter => c.is_alphabetic(), Char::Digit => is_digit(c), Char::Word => is_word(c), Char::Space => c.is_whitespace(), Char::NotSpace => !c.is_whitespace(), Char::Any => c != '\n' }
    }
}
fn has(set: &[Char], c: char) -> bool { set.iter().any(|x| x.has(c)) }

// ---- Lecture du motif
struct Reader<'a> { rest: &'a str, groups: usize }

impl Reader<'_> {
    fn take(&mut self, start: &str) -> bool { let Some(rest) = self.rest.strip_prefix(start) else { return false }; self.rest = rest; true }
    fn next(&mut self) -> char { let c = self.rest.chars().next().expect("motif inachevé"); self.rest = &self.rest[c.len_utf8()..]; c }

    /// Jusqu'à la parenthèse fermante, ou à la fin.
    fn branches(&mut self) -> Vec<Vec<Node>> {
        let mut all = vec![vec![]];
        while !self.rest.is_empty() && !self.take(")") {
            if self.take("|") { all.push(vec![]); continue; }
            let node = self.node();
            let node = match self.count() { Some((min, max)) => Node::Repeat(Box::new(node), min, max), None => node };
            all.last_mut().expect("branche").push(node);
        }
        all
    }

    fn node(&mut self) -> Node {
        if self.take("(?<!") { return Node::NotBefore(self.only_set()); }
        if self.take("(?!") { return Node::NotAfter(self.only_set()); }
        if self.take("(?:") { return Node::Group(self.branches(), None); }
        if self.take("(?<x>") { return Node::Group(self.branches(), Some(0)); }
        match self.next() {
            '(' => { self.groups += 1; let place = self.groups; Node::Group(self.branches(), Some(place)) }
            '[' => Node::One(self.set()),
            '^' => Node::Start,
            '$' => Node::End,
            '.' => Node::One(vec![Char::Any]),
            '\\' if self.take("b") => Node::WordEdge,
            '\\' if self.take("1") => Node::Again(1),
            '\\' => Node::One(vec![self.escaped()]),
            c => Node::One(vec![Char::Between(c, c)]),
        }
    }
    fn only_set(&mut self) -> Vec<Char> { assert!(self.take("[")); let set = self.set(); assert!(self.take(")")); set }

    fn set(&mut self) -> Vec<Char> {
        let mut all = vec![];
        while !self.take("]") {
            let c = match self.next() { '\\' => self.escaped(), c => Char::Between(c, c) };
            let range = self.rest.starts_with('-') && !self.rest.starts_with("-]");
            all.push(match c { Char::Between(from, _) if range => { self.next(); Char::Between(from, self.next()) } c => c });
        }
        all
    }
    fn escaped(&mut self) -> Char {
        if self.take("p{L}") { return Char::Letter; }
        match self.next() { 'd' => Char::Digit, 'w' => Char::Word, 's' => Char::Space, 'S' => Char::NotSpace, c => { assert!(!c.is_alphanumeric()); Char::Between(c, c) } }
    }

    fn count(&mut self) -> Option<(usize, usize)> {
        if self.take("*") { return Some((0, usize::MAX)); }
        if self.take("+") { return Some((1, usize::MAX)); }
        if self.take("?") { return Some((0, 1)); }
        if !self.take("{") { return None; }
        let (count, rest) = self.rest.split_once('}').expect("motif inachevé");
        self.rest = rest;
        let (min, max) = count.split_once(',').unwrap_or((count, count));
        Some((min.parse().expect("nombre"), if max.is_empty() { usize::MAX } else { max.parse().expect("nombre") }))
    }
}

// ---- Recherche
/// Une tentative : le texte, et le début et la fin des groupes retenus.
struct Try<'a> { text: &'a [char], groups: [Option<(usize, usize)>; 8] }
type Next<'n, 'a> = &'n mut dyn FnMut(&mut Try<'a>, usize) -> bool;

impl<'a> Try<'a> {
    fn before(&self, at: usize) -> Option<char> { at.checked_sub(1).map(|i| self.text[i]) }

    /// Lit ces éléments depuis `at`, puis demande à `next` si la suite convient ; sinon, essaie autrement.
    fn all(&mut self, nodes: &[Node], at: usize, next: Next<'_, 'a>) -> bool {
        let Some((first, rest)) = nodes.split_first() else { return next(self, at) };
        self.one(first, at, &mut |t, at| t.all(rest, at, next))
    }

    fn one(&mut self, node: &Node, at: usize, next: Next<'_, 'a>) -> bool {
        let here = self.text.get(at).copied();
        match node {
            Node::One(set) => here.is_some_and(|c| has(set, c)) && next(self, at + 1),
            Node::Group(branches, place) => branches.iter().any(|branch| self.all(branch, at, &mut |t, end| {
                let Some(place) = *place else { return next(t, end) };
                let old = t.groups[place].replace((at, end));
                next(t, end) || { t.groups[place] = old; false }
            })),
            Node::Repeat(node, min, max) => self.repeat(node, *min, *max, at, next),
            Node::Again(place) => self.groups[*place].is_some_and(|(from, to)| self.text[at..].starts_with(&self.text[from..to]) && next(self, at + to - from)),
            Node::NotBefore(set) => !self.before(at).is_some_and(|c| has(set, c)) && next(self, at),
            Node::NotAfter(set) => !here.is_some_and(|c| has(set, c)) && next(self, at),
            Node::WordEdge => self.before(at).is_some_and(is_word) != here.is_some_and(is_word) && next(self, at),
            Node::Start => at == 0 && next(self, at),
            Node::End => at == self.text.len() && next(self, at),
        }
    }

    /// Le plus de fois possible d'abord.
    fn repeat(&mut self, node: &Node, min: usize, max: usize, at: usize, next: Next<'_, 'a>) -> bool {
        if let Node::One(set) = node { // sans récursion : une ligne peut être longue
            let most = self.text[at..].iter().take(max).take_while(|c| has(set, **c)).count();
            return (min..=most).rev().any(|n| next(self, at + n));
        }
        max > 0 && self.one(node, at, &mut |t, end| t.repeat(node, min.saturating_sub(1), max - 1, end, next)) || min == 0 && next(self, at)
    }
}

impl Pattern {
    pub fn new(source: &str) -> Pattern {
        let any_case = source.starts_with("(?i)");
        let mut reader = Reader { rest: source.trim_start_matches("(?i)"), groups: 0 };
        Pattern { all: vec![Node::Group(reader.branches(), None)], any_case }
    }

    /// Début et fin de chaque partie reconnue, ou de son groupe `x`. Elles ne se recouvrent pas.
    pub fn matches(&self, text: &[char]) -> Vec<(usize, usize)> {
        let lower: Vec<char>;
        let text = if self.any_case { lower = text.iter().map(|c| c.to_lowercase().next().unwrap_or(*c)).collect(); &lower[..] } else { text };
        let (mut found, mut at) = (vec![], 0);
        while at <= text.len() {
            let (mut attempt, mut end) = (Try { text, groups: [None; 8] }, at);
            if attempt.all(&self.all, at, &mut |_, to| { end = to; true }) && end > at { found.push(attempt.groups[0].unwrap_or((at, end))); at = end; } else { at += 1; }
        }
        found
    }
}
