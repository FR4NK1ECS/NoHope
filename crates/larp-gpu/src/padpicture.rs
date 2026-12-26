//! The picture of the pad on the title's "Control scheme" settings page.
//!
//! The page shows an Xbox pad between two lists of button icons. The icons
//! are of the icon movie and follow the pad in use (`larp_game::prompts`);
//! the pad is a streamed texture of the title's, of one level. While a
//! PlayStation pad is the one in use ([`show_when`]), a drawing of a
//! DualSense is uploaded in its place, where its read is detiled
//! (`crate::mips`). Nothing else about the texture changes: same size and
//! format, and the title's own memory is not written.
//!
//! The texture is recognised by its shape and the hash of its bytes as the
//! title reads them, so no other picture can be taken for it, and a build of
//! the title with another picture keeps its own. The choice is made as the
//! texture is read; with the keyboard or mouse in use it goes by the pad
//! used last (`larp_hle` `playstation_pad`). Where there is a choice the
//! texture is not one of the kept ones, whichever picture it holds: the
//! title reads it again each time the settings open, and a pad changed in
//! between shows then.
//!
//! `padpicture/dualsense.bc7` is `padpicture/dualsense.svg` at 1024x512
//! (the page shows it at 3:2), compressed: the blocks alone, with no header.

use std::sync::OnceLock;

use larp_formats::texture::{Dimension, Layout};

/// The picture's size in texels, and its rows of blocks in bytes and number.
const SIZE: [u32; 2] = [1024, 512];
const ROW_BYTES: usize = 4096;
const ROWS: usize = 128;

/// The hash of the title's Xbox pad, tiled as it is read (Series 1.0.2.1).
const TITLE_PAD: [u8; 32] = [
    0xe6, 0x22, 0xd3, 0x8d, 0x3e, 0xc0, 0x81, 0x4b, 0xc5, 0xae, 0x86, 0x3f, 0x08, 0xee, 0x2e, 0xf8,
    0xf5, 0x84, 0xa6, 0x75, 0x86, 0xdc, 0xb9, 0xe7, 0x0e, 0x7c, 0x27, 0x44, 0x25, 0x23, 0xc9, 0x31,
];

/// The blocks of the picture that takes its place, row after row.
static DUALSENSE: &[u8; ROW_BYTES * ROWS] = include_bytes!("padpicture/dualsense.bc7");

/// Tells whether a PlayStation pad is the one in use now.
pub type InUse = Box<dyn Fn() -> bool + Send + Sync>;

static IN_USE: OnceLock<InUse> = OnceLock::new();

/// Shows the DualSense whenever `in_use` says so as the picture is read. The
/// first call counts; without one the title keeps its picture.
pub fn show_when(in_use: InUse) {
    let _ = IN_USE.set(in_use);
}

/// Whether `tiled`, the whole of a texture laid out as `layout`, is the
/// title's pad. Always false when nothing can take its place.
pub(crate) fn is_title_pad(layout: &Layout, tiled: &[u8]) -> bool {
    IN_USE.get().is_some() && is_picture(layout, tiled, &TITLE_PAD)
}

/// Whether `tiled` holds the picture of hash `hash`. Only a texture of its
/// shape is hashed.
fn is_picture(layout: &Layout, tiled: &[u8], hash: &[u8; 32]) -> bool {
    let d = &layout.desc;
    d.dimension == Dimension::Tex2d
        && [d.width, d.height] == SIZE
        && [d.depth, d.mips, d.samples] == [1; 3]
        && [d.element_bytes, d.block] == [16, 4]
        && usize::try_from(layout.size)
            .ok()
            .and_then(|size| tiled.get(..size))
            .is_some_and(|bytes| blake3::hash(bytes).as_bytes() == hash)
}

/// The rows of blocks to show in place of the title's pad: none while no
/// PlayStation pad is in use.
pub(crate) fn picture() -> Option<&'static [u8]> {
    let in_use = IN_USE.get().is_some_and(|in_use| in_use());
    tracing::info!(dualsense = in_use, "settings: the picture of the pad is read");
    in_use.then_some(DUALSENSE.as_slice())
}

/// Writes the rows of `picture` into upload memory whose rows are `pitch`
/// bytes apart. False, with nothing written, if it does not hold them.
pub(crate) fn write(picture: &[u8], linear: &mut [u8], pitch: usize) -> bool {
    if pitch < ROW_BYTES || linear.len() < pitch * (ROWS - 1) + ROW_BYTES {
        return false;
    }
    for (to, from) in linear.chunks_mut(pitch).zip(picture.chunks_exact(ROW_BYTES)) {
        to[..ROW_BYTES].copy_from_slice(from);
    }
    true
}

#[cfg(test)]
mod tests {
    use super::*;
    use larp_formats::texture::{Desc, Swizzle};

    fn layout(change: impl FnOnce(&mut Desc)) -> Layout {
        let mut desc = Desc {
            dimension: Dimension::Tex2d,
            width: SIZE[0],
            height: SIZE[1],
            depth: 1,
            mips: 1,
            element_bytes: 16,
            block: 4,
            samples: 1,
            swizzle: Swizzle::LINEAR,
        };
        change(&mut desc);
        Layout::new(&desc).unwrap()
    }

    #[test]
    fn a_picture_is_known_by_all_its_bytes_and_no_others() {
        let pad = layout(|_| {});
        let mut bytes: Vec<u8> = (0..pad.size).map(|i| (i % 251) as u8).collect();
        let hash = *blake3::hash(&bytes).as_bytes();
        assert!(is_picture(&pad, &bytes, &hash));
        // Memory past the texture is not part of it; a part of it is not it.
        bytes.push(1);
        assert!(is_picture(&pad, &bytes, &hash));
        assert!(!is_picture(&pad, &bytes[..pad.size as usize - 1], &hash));
        bytes[70_000] ^= 1;
        assert!(!is_picture(&pad, &bytes, &hash));
    }

    #[test]
    fn a_texture_of_another_shape_is_not_the_picture() {
        let others: [fn(&mut Desc); 6] = [
            |d| d.width = 512,
            |d| d.height = 1024,
            |d| d.depth = 2,
            |d| d.mips = 2,
            |d| d.element_bytes = 8,
            |d| d.block = 1,
        ];
        for change in others {
            let other = layout(change);
            let bytes = vec![7; other.size as usize];
            assert!(!is_picture(&other, &bytes, blake3::hash(&bytes).as_bytes()), "{:?}", other.desc);
        }
    }

    #[test]
    fn rows_go_to_their_pitch_and_leave_the_padding() {
        let pitch = ROW_BYTES + 256;
        // The last row need not be followed by its padding.
        let mut linear = vec![0xAA; pitch * (ROWS - 1) + ROW_BYTES];
        assert!(write(DUALSENSE.as_slice(), &mut linear, pitch));
        for (row, from) in linear.chunks(pitch).zip(DUALSENSE.chunks_exact(ROW_BYTES)) {
            assert_eq!(&row[..ROW_BYTES], from);
            assert!(row[ROW_BYTES..].iter().all(|&b| b == 0xAA));
        }
        assert!(!write(DUALSENSE.as_slice(), &mut linear[1..], pitch));
        assert!(!write(DUALSENSE.as_slice(), &mut linear, ROW_BYTES - 1));
    }

    #[test]
    fn the_drawing_is_whole_and_clear_at_its_corners() {
        // A BC7 block whose first byte is 0 is of no mode.
        assert!(DUALSENSE.chunks_exact(16).all(|block| block[0] != 0));
        // Mode 6 with both alpha endpoints 0: the page shows through.
        for block in [0, 255, 127 * 256, 128 * 256 - 1] {
            let bits = u128::from_le_bytes(DUALSENSE[block * 16..][..16].try_into().unwrap());
            assert_eq!(bits & 0x7F, 0x40, "block {block} is of mode 6");
            // Two alphas of 7 bits, then the lowest bit of each endpoint.
            assert_eq!(bits >> 49 & 0xFFFF, 0, "block {block} is clear");
        }
    }
}
