namespace Worship;

internal static class Samples
{
    internal static IEnumerable<Song> All =>
    [
        new(new("52d0920b-6db0-477d-a180-b65b2b476001"), """
        {title: Morning Light}
        {author: Worship Inc • Demo}
        {key: A}

        {start_of_verse: Verse 1}
        [A]Morning light across the [D]water
        [A]Quiet streets begin to [E]sing
        [F#m]Every breath a new be[D]ginning
        [A]Every [E]heart an offer[A]ing
        {end_of_verse}

        {start_of_chorus: Chorus}
        [D]We lift our [A]voices
        [E]We lift our [F#m]eyes
        [D]Here in Your [A]presence
        [E]Let our praises [A]rise
        {end_of_chorus}

        {start_of_verse: Verse 2}
        [A]As the day unfolds be[D]fore us
        [A]Keep us close in all we [E]do
        [F#m]Through the noise and through the [D]stillness
        [A]We will [E]turn our hearts to [A]You
        {end_of_verse}

        {start_of_bridge: Bridge}
        [F#m]From the hills to the [D]sea
        [A]From the streets to the [E]fields
        [F#m]Let the sound of Your [D]love
        [A]Ring out [E]over [A]me
        {end_of_bridge}
        """),
        new(new("52d0920b-6db0-477d-a180-b65b2b476002"), """
        {title: A Place at the Table}
        {author: Worship Inc • Demo}
        {key: G}
        {start_of_verse: Verse}
        [G]Bring the bread and [C]pour the wine
        [G]Pull another [D]chair
        [Em]There is room for [C]every one
        [G]Gathered [D]here in [G]prayer
        {end_of_verse}
        {start_of_chorus: Chorus}
        [C]Here at the [G]table
        [D]Grace is our [Em]song
        [C]Here at the [G]table
        [D]We all be[G]long
        {end_of_chorus}
        """),
        new(new("52d0920b-6db0-477d-a180-b65b2b476003"), """
        {title: Carry Peace}
        {author: Worship Inc • Demo}
        {key: D}
        {start_of_verse: Verse}
        [D]When the last note [G]fades away
        [Bm]And the doors swing [A]wide
        [D]May we take the [G]peace we found
        [D]To the [A]world out[D]side
        {end_of_verse}
        {start_of_chorus: Chorus}
        [G]Carry peace, [D]carry light
        [A]Through the day and [Bm]through the night
        [G]Carry hope in [D]all we do
        [A]Lead us home to [D]You
        {end_of_chorus}
        """)
    ];
}
