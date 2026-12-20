---
name: "Blazorly — Inspection Docket"
description: "A proof-led local coding harness site that behaves like a working change-control docket."
colors:
  inspection-paper: "#edf1ed"
  paper-bright: "#f8fbf8"
  paper-deep: "#dde5df"
  ink: "#11130f"
  ink-soft: "#353b30"
  muted: "#596052"
  verified-signal: "#d8ff3f"
  stale-flag: "#ff4b2b"
  stale-flag-ink: "#b52f16"
  blueprint-blue: "#2148de"
typography:
  display:
    fontFamily: "Saira Condensed, Arial Narrow, sans-serif"
    fontSize: "6rem"
    fontWeight: 900
    lineHeight: 0.84
    letterSpacing: "-0.018em"
  headline:
    fontFamily: "Saira Condensed, Arial Narrow, sans-serif"
    fontSize: "3.6rem"
    fontWeight: 800
    lineHeight: 0.94
    letterSpacing: "-0.012em"
  title:
    fontFamily: "Saira Condensed, Arial Narrow, sans-serif"
    fontSize: "2rem"
    fontWeight: 600
    lineHeight: 0.94
    letterSpacing: "-0.012em"
  body:
    fontFamily: "Atkinson Hyperlegible Next, Helvetica Neue, Arial, sans-serif"
    fontSize: "17px"
    fontWeight: 400
    lineHeight: 1.56
    letterSpacing: "0em"
  label:
    fontFamily: "Spline Sans Mono, ui-monospace, SFMono-Regular, Menlo, monospace"
    fontSize: "11px"
    fontWeight: 600
    lineHeight: 1.5
    letterSpacing: "0.06em"
rounded:
  none: "0px"
spacing:
  gutter: "clamp(20px, 4vw, 56px)"
  section: "72px"
  section-compact: "54px"
components:
  button-primary:
    backgroundColor: "{colors.verified-signal}"
    textColor: "{colors.ink}"
    rounded: "{rounded.none}"
    padding: "11px 17px"
  button-primary-hover:
    backgroundColor: "{colors.ink}"
    textColor: "{colors.verified-signal}"
  button-secondary:
    backgroundColor: "{colors.inspection-paper}"
    textColor: "{colors.ink}"
    rounded: "{rounded.none}"
    padding: "11px 17px"
  nav-cta:
    backgroundColor: "{colors.verified-signal}"
    textColor: "{colors.ink}"
    padding: "7px 15px"
  receipt-sheet:
    backgroundColor: "{colors.paper-bright}"
    textColor: "{colors.ink}"
    rounded: "{rounded.none}"
    padding: "0 22px 18px"
  install-command:
    backgroundColor: "{colors.ink}"
    textColor: "{colors.inspection-paper}"
    padding: "12px 14px"
---

# Design System: Blazorly — Inspection Docket

## Overview

**Creative North Star: "The Inspection Docket"**

This is the working paperwork of a change-control desk, not a dark developer landing page. The site behaves like a controlled document: a cool paper field, dense ink type, numbered operations, stamped status cells, and a receipt sheet that reads as evidence rather than decoration. The reader should feel that the product's claim could be checked, not merely admired.

The world owns the page's structure. Chartreuse marks verified states, primary action, and the install band; vermilion is reserved for proof that has gone stale. The signature moment is a Change Receipt placed directly in the hero: criteria, evidence rows, a workspace seal, and a control that makes the whole record go stale after an edit. That is product truth rendered as a live object, not a screenshot of one.

Typography comes from industrial form-making: compressed heavy headlines, a highly legible humanist body, and mono for identifiers, evidence, and measurements. The density is deliberate, but the reading path stays plain: a visitor can understand the difference, see the receipt, and download the app without decoding the metaphor.

**Key Characteristics:**

- Cool green-grey inspection paper with ink-black rules and square corners.
- Chartreuse for verified state and primary action; vermilion only when proof is stale.
- Numbered operations only where the numbers describe a real sequence.
- One live Change Receipt carries the proof story; no stock feature-card grid.
- Self-hosted Saira Condensed, Atkinson Hyperlegible Next, and Spline Sans Mono type.

## Colors

Cool paper and dense ink establish the document; the two high-chroma colors are states with jobs, not decoration.

### Primary
- **Verified Signal** (`{colors.verified-signal}`): the primary action fill, verified-stamp fill, criterion marks, install band, and highlighter under the hero headline. It means action or a passing state.

### Secondary
- **Stamp Vermilion** (`{colors.stale-flag}`): the stale-stamp background and stale criterion marks only. It is never a general alert or decorative accent.
- **Stale Flag Ink** (`{colors.stale-flag-ink}`): the darker text token for UNVERIFIED, CHANGED, and other small stale-state copy that must meet contrast on paper.

### Tertiary
- **Blueprint Blue** (`{colors.blueprint-blue}`): links, focus outlines, and small navigational emphasis. It never fills a large field.

### Neutral
- **Inspection Paper** (`{colors.inspection-paper}`): the page field and ordinary secondary surfaces.
- **Paper Bright** (`{colors.paper-bright}`): the receipt sheet and raised fields.
- **Paper Deep** (`{colors.paper-deep}`): alternating section tint and scrollbar track.
- **Ink** (`{colors.ink}`): body headings, rules, dark bands, and the command-block ground.
- **Ink Soft** (`{colors.ink-soft}`): long-form body copy; still near-black and comfortably legible.
- **Muted Ink** (`{colors.muted}`): labels, metadata, captions, and secondary notes.

### Named Rules

**The Rare Stamp Rule.** Vermilion (and its dark text token) appears only when evidence has become stale. It is not an alert color, hover accent, or decorative mark.

**The Signal Surface Rule.** Chartreuse can own a full field — the install band — and otherwise marks primary actions and verified state. Do not scatter it as a generic highlight.

**The Cool Ground Rule.** The page field stays a cool green-grey inspection paper. Do not warm it toward cream or beige.

## Typography

**Display Font:** Saira Condensed (with Arial Narrow, sans-serif)  
**Body Font:** Atkinson Hyperlegible Next (with Helvetica Neue, Arial, sans-serif)  
**Label / Mono Font:** Spline Sans Mono (with ui-monospace, Menlo, monospace)

**Character:** Saira Condensed gives the page the compressed authority of a stamped form heading. Atkinson Hyperlegible Next keeps long evidence prose easy to read without looking neutral; Spline Sans Mono makes identifiers, criteria evidence, and measurements feel recorded.

### Hierarchy

- **Display** (900, `clamp(4.2rem, 8.4vw, 6rem)`, 0.79–0.84 line-height): the hero headline only.
- **Headline** (800, `clamp(2.5rem, 4.4vw, 3.6rem)`, 0.94): page titles and section headings; uppercase.
- **Title** (600–800, 1.45–2.4rem, ~0.94): feature names, step names, receipt rows.
- **Body** (400–700, 17px, 1.56): evidence prose and explanatory copy, kept to roughly 46–60ch where it runs long.
- **Label** (600, 11px, 0.06em tracking, uppercase, mono): index links, field labels, metadata, controls, and evidence identifiers.

### Named Rules

**The Heading Carries the Weight Rule.** Headings stand on their own. No kicker, eyebrow, or decorative label appears above a heading.

**The Measurement Rule.** Mono type is for code, identifiers, evidence, timestamps, and numeric metadata. It is not a costume for technical tone.

## Layout

The page uses `min(1240px, calc(100% - 2 * gutter))` with a gutter of `clamp(20px, 4vw, 56px)`. Inside it, the dominant arrangement is an asymmetric spread: a large heading column paired with a narrower explanatory or evidence column. `72px` section padding (shrinking to `54px` on small screens) and 1px rules carry the rhythm; there is more air above a heading than below it.

The hero uses a `1.34fr / 0.86fr` split: the thesis and download actions left, the Change Receipt sheet right. Features use a plain heading/body split; receipt operations use a numbered row with a dedicated number column. The sticky header is `72px` high on desktop and `62px` on small screens, collapsing to a full-width Index menu at 900px.

Breakpoints are 1040px (header metadata hides, spec lists simplify), 900px (single-column spreads, mobile navigation), and 620px (single-column lists, stacked comparisons, wrapped command lines). No text content is hidden behind a card at narrow widths.

**The Dossier Spine Rule.** Sections are separated by rules and document labels, never by a grid of floating cards. Use the full page width for a statement, a receipt, or a numbered operation before introducing another column.

## Elevation & Depth

The system is almost flat. Depth is printed, not lifted: 1px ink borders, 2px section rules, filled paper fields, and tonal section changes do the structural work. Buttons and list rows sit flat on the paper.

The single exception is the paper object: receipt sheets and framed screenshots carry a soft, offset-free paper shadow, as if a sheet were laid on the desk. Stamps rotate at 2–3° and feel rubber-stamped rather than embossed. No glass, blur, bevel, or neon glow.

### Shadow Vocabulary

- **paper-lift** (`0 24px 70px rgba(17, 19, 15, 0.17)`): receipt sheet, social artwork, and framed screenshots only.

**The Sheet-on-Desk Rule.** Only a paper object may cast a shadow. Navigation, cards, list rows, and install blocks stay flat.

## Shapes

Corner style is strictly square for page chrome, buttons, panels, and rules (`0px`), except the favicon's 3px app-icon radius. Rectangles and 1px borders carry every control. Buttons are tagged rectangles, not pills; stamps are rotated border boxes; the receipt has a dashed fold line and square criterion marks. There are no polygons, circles, or clipped corners in the delivered interface.

**The Flat Rectangle Rule.** Use square corners and ink borders. Do not soften the interface into pill buttons, rounded cards, or soft-shadowed tiles.

## Components

### Buttons
- **Shape:** square rectangle (`0px`), 1px ink border, min-height `46px`, padding `11px 17px`.
- **Primary:** Verified Signal fill with Ink text; label in mono uppercase; inline arrow icon when a direction cue is needed.
- **Hover / Focus:** hover inverts to Ink ground and Signal text (or Paper text for secondary); focus uses the 3px blueprint-blue outline with offset.
- **Secondary:** paper ground with an ink border. Inside the Signal band it remains ink-bordered and inverts on hover.

### Navigation
- **Style:** sticky Inspection Paper bar, 1px ink bottom border, 72px high. Brand is a 32px ink square with a Signal letter followed by the Saira wordmark.
- **Default / Hover / Active:** links are 11px mono uppercase; hover inverts to ink with paper text; current page gets a 3px Signal underline inset. A separate small document id sits beside the wordmark.
- **Mobile:** at 900px the links collapse into an Index button and a full-width paper menu with 48px tap rows. Escape closes it and returns focus to the button.

### Change Receipt (signature)

- **Structure:** a Paper Bright sheet with a 1px ink border, soft `paper-lift` shadow, dashed vertical fold, header `CHANGE RECEIPT / example`, rotated PROVEN stamp, two criterion rows, workspace-seal row, and a mono toggle.
- **State:** default state uses Signal for the stamp fill and criterion marks, with PROVEN and MATCH copy. `data-stale="true"` turns the stamp and marks Stamp Vermilion, switches statuses to UNVERIFIED/CHANGED, uses Stale Flag Ink for small stale text, and swaps the button to “Reset receipt.”
- **Composition:** the receipt is an actual part of the hero, not a screenshot; the edit simulation is an authored state change that leaves the rest of the page visible.

### Install Command Block
- **Style:** ink ground, paper text, 1px ink border; top tabs share a 1px paper-light divider, with the selected tab on Signal; command row uses Spline Sans Mono.
- **Behavior:** Copy gives immediate "Copied" feedback; install tabs swap the Unix and Windows command. Long commands wrap as blocks on phones, while inline flags remain whole tokens.

### Page Index
- **Style:** a ruled row of 11px mono uppercase links at the top of inner pages; no cards, no icons.
- **Behavior:** in-page anchors; active-page navigation is separately marked in the header.

### Section Steps / Dossier List
- **Style:** 1px top and bottom rules, bold Saira titles, ink body copy, and no enclosing boxes. Numbered steps use the number only where the sequence is real. Dossier labels sit under the feature title, never above it as an eyebrow.
- **State:** all content is visible by default; no hover-only information is needed to understand a step.

## Do's and Don'ts

### Do:
- **Do** keep the page field on Inspection Paper with ink-black text and 1px ink rules.
- **Do** use Verified Signal for primary actions, verified stamps, criterion marks, and the install band.
- **Do** reserve Stamp Vermilion and Stale Flag Ink for stale proof; pair every stale state with explicit UNVERIFIED/CHANGED language.
- **Do** set display headings in self-hosted Saira Condensed and body copy in Atkinson Hyperlegible Next; keep metadata in Spline Sans Mono.
- **Do** use the live receipt, evidence lines, timestamps, seals, and the edit simulation as content a visitor can inspect.
- **Do** state platform and verification limits next to the download and in the FAQ: macOS Apple Silicon desktop; Git plus a captured check command for clean verification.
- **Do** keep button corners and panel corners square, with a 3px blueprint-blue focus outline.

### Don't:
- **Don't** warm the ground toward cream, beige, or parchment; the field is cool inspection paper.
- **Don't** add a kicker or eyebrow above a heading, or number a section unless the sequence itself matters.
- **Don't** use gradient text, glass blur, neon glows, drop-shadowed rounded cards, or icon-tile feature grids.
- **Don't** use vermilion as general decoration or a generic error color; it means the proof went stale.
- **Don't** use emoji or Unicode glyphs as icons; directional arrows are punctuation, while interface icons are inline SVG.
- **Don't** print "verified" in a mutable state without its evidence status; never show a chartreuse verified fill for stale content.
- **Don't** let a paragraph run past roughly 80 characters; use 46–60ch measures for long-form site copy.
