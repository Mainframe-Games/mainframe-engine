// The showcase games (Forest and Neon, in the mainframe-engine-showcase repository): their screenshots, shared by the
// landing page's Showcase section (`shots`, six each) and the /showcase/ page (all of them). Images are in docs/images.
export const showcaseRepo = 'https://github.com/Mainframe-Games/mainframe-engine-showcase';

export interface Shot {
  src: string;
  title: string;
  text: string;
}

export interface Game {
  id: string;
  /** Its folder in the showcase repository's Examples/. */
  folder: string;
  name: string;
  tagline: string;
  about: string;
  shows: string[];
  /** The six README shots: the landing page's and the head of the /showcase/ gallery. */
  shots: Shot[];
  /** Everything else: reference shots, menus. */
  more: Shot[];
}

export const forest: Game = {
  id: 'forest',
  folder: 'Forest',
  name: 'The Forest',
  tagline: 'a first-person walk through a generated valley',
  about:
    'A 320 m valley generated at load: a stream with a fall, pools and a log bridge running into a pond, a beach, cliffs and distant mountains, a log cabin with a fire, about 2 400 trees, bushes, grass and ferns, under a physical morning sky.',
  shows: [
    'Terrain, trees, rivers and water from the engine\'s world tools',
    'Volumetric fog, light shafts, PCSS shadows, GTAO, light probes',
    'Screen-space reflections, refraction and caustics, depth of field, TAA',
    'Async loading with a loading screen, a pause menu with live graphics settings',
    'Procedural audio, no recordings: the stream, wind, birds and the fire',
  ],
  shots: [
    { src: 'forest/readme-glade.jpg', title: 'Glade', text: 'Volumetric fog shafts, back-lit translucent grass' },
    { src: 'forest/readme-woodland.jpg', title: 'Woodland', text: 'PCSS soft shadows, GTAO, light probes' },
    { src: 'forest/readme-pond.jpg', title: 'Misty pond', text: 'Screen-space reflections, impostor canopies' },
    { src: 'forest/readme-fall.jpg', title: 'The fall', text: 'Refraction and caustics on the gravel bed' },
    { src: 'forest/readme-ferns.jpg', title: 'Fern floor', text: '32-tap depth of field, near and far' },
    { src: 'forest/readme-cabin.jpg', title: 'The cabin', text: 'Firelight with cube shadows, particles, scanned furniture' },
  ],
  more: [
    { src: 'forest/r1-glade.png', title: 'R1 Glade', text: 'A back-lit meadow under the sun, the glade\'s trees in the haze' },
    { src: 'forest/r2-fall.png', title: 'R2 The fall', text: 'The drop between rocks and birches, the haze and the sun behind' },
    { src: 'forest/r3-bridge.png', title: 'R3 Log bridge', text: 'Up the stream to the log bridge between birches' },
    { src: 'forest/r4-vista.png', title: 'R4 Misty pond', text: 'From the pond\'s south shore up the hazy valley into the sun' },
    { src: 'forest/r5-floor.png', title: 'R5 Fern dell', text: 'Low along a mossy log among ferns, a shallow focus' },
    { src: 'forest/r6-pines.png', title: 'R6 Pines', text: 'Tall pines against the sun from a glade on the outcrop' },
    { src: 'forest/r7-fall-close.png', title: 'R7 The fall, close', text: 'The jet and its spray into the light' },
    { src: 'forest/r8-woodland.png', title: 'R8 Woodland', text: 'The path through the mixed wood, straight into the sun' },
    { src: 'forest/r9-cabin.png', title: 'R9 Cabin', text: 'Inside the log cabin, across the table to the fire' },
    { src: 'forest/loading.jpg', title: 'Loading screen', text: 'The valley generates on a worker thread behind it' },
    { src: 'forest/menu-graphics.jpg', title: 'Pause menu: Graphics', text: 'Every rendering setting, applied live' },
    { src: 'forest/menu-cameras.jpg', title: 'Pause menu: Cameras', text: 'The reference shots, a fly-over and a free camera' },
  ],
};

export const neon: Game = {
  id: 'neon',
  folder: 'Neon',
  name: 'Neon',
  tagline: 'a cyberpunk loft 20 floors up, in the rain',
  about:
    'A two-bedroom industrial loft in a rainy neon city at night. Open the doors, run the shower, flip the lights, watch TV, play music, sit at a computer whose six monitors are live and whose terminal runs the apartment, and step out on the balcony over the traffic.',
  shows: [
    'Paths: traffic and an airship on closed curves',
    'Sub-viewport textures: live monitors and a TV feed',
    'Nearest-light selection over about 16 room lights',
    'Instanced towers, holograms, emissive facades and rain',
    'Water, steam and misting glass in the shower',
  ],
  shots: [
    { src: 'neon/readme-loft.jpg', title: 'The loft', text: 'The city through the window wall, a koi hologram' },
    { src: 'neon/readme-balcony.jpg', title: 'The balcony', text: 'Instanced towers, traffic on curves, rain' },
    { src: 'neon/readme-computer.jpg', title: 'The rig', text: 'Six live sub-viewport monitors and a terminal' },
    { src: 'neon/readme-skyline.jpg', title: 'The skyline', text: 'Holograms, an ad airship, emissive facades' },
    { src: 'neon/readme-mezzanine.jpg', title: 'The mezzanine', text: '16 room lights, nearest-light selection, the TV feed' },
    { src: 'neon/readme-shower.jpg', title: 'The shower', text: 'Water, steam and misting glass' },
  ],
  more: [
    { src: 'neon/readme-bedroom.jpg', title: 'The bedroom', text: 'Neon through the blinds' },
    { src: 'neon/readme-kitchen.jpg', title: 'The kitchen', text: 'Concrete, steel and the city glow' },
    { src: 'neon/n1-loft.png', title: 'N1 The loft', text: 'The living room from the loft, the TV on' },
    { src: 'neon/n2-computer.png', title: 'N2 The computer room', text: 'The stereo playing' },
    { src: 'neon/n3-shower.png', title: 'N3 The bathroom', text: 'The shower running' },
    { src: 'neon/n4-balcony.png', title: 'N4 The balcony', text: 'Looking down at the boulevard' },
    { src: 'neon/n5-skyline.png', title: 'N5 The skyline', text: 'Holograms and an airship from the balcony' },
    { src: 'neon/n6-bedroom.png', title: 'N6 Bedroom 2', text: 'The second bedroom' },
    { src: 'neon/n7-kitchen.png', title: 'N7 The kitchen', text: 'The kitchen at night' },
    { src: 'neon/n8-windows.png', title: 'N8 The window wall', text: 'The living room and the city beyond' },
  ],
};

export const games = [forest, neon];
