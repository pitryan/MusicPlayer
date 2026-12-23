using System.Net;
using System.Text;

namespace MusicPlayer.Library.Tests;

/// <summary>Membaca jawaban lookup rilis MusicBrainz (bentuk JSON-nya disalin dari jawaban asli, dipersingkat).</summary>
public sealed class MusicBrainzClientTests
{
    private const string ReleaseJson = """
        {
          "id": "rel", "title": "Album",
          "artist-credit": [{ "name": "Band", "joinphrase": "", "artist": { "id": "band", "name": "Band", "sort-name": "Band", "aliases": [] } }],
          "genres": [{ "name": "rock", "count": 1 }],
          "release-group": { "id": "rg", "primary-type": "Album", "genres": [{ "name": "alternative rock", "count": 28 }] },
          "relations": [
            { "type": "producer", "target-type": "artist", "target-credit": "", "artist": { "id": "p", "name": "Producer", "sort-name": "Producer" } },
            { "type": "amazon asin", "target-type": "url", "url": { "resource": "https://amazon.example/x" } }
          ],
          "media": [{
            "position": 1, "track-count": 1,
            "tracks": [{
              "id": "t1", "position": 1, "number": "1", "title": "Song", "length": 284000,
              "recording": {
                "id": "rec1", "title": "Song", "isrcs": ["GBAYE9700001"],
                "genres": [{ "name": "alternative rock", "count": 7 }],
                "relations": [
                  { "type": "mix", "target-type": "artist", "target-credit": "", "attributes": ["medium 2"], "artist": { "id": "m", "name": "Mixer", "sort-name": "Mixer" } },
                  { "type": "mashes up", "target-type": "recording", "recording": { "id": "other" } },
                  { "type": "performance", "target-type": "work", "work": {
                      "id": "work1", "title": "Song",
                      "relations": [
                        { "type": "composer", "target-type": "artist", "target-credit": "C.", "artist": { "id": "c", "name": "Composer", "sort-name": "Composer, The" } }
                      ] } }
                ]
              }
            }]
          }]
        }
        """;

    [Fact]
    public async Task GetRelease_ReadsRelations_Works_AndGenres()
    {
        var client = new MusicBrainzClient(new HttpClient(new FixedResponse(ReleaseJson)));

        var release = await client.GetReleaseAsync("rel", CancellationToken.None);
        var track = release.Media[0].Tracks[0];

        Assert.Equal(["producer"], release.Relations.Select(r => r.Type)); // relasi URL dilewati
        Assert.Null(release.Relations[0].Credit);
        Assert.Equal(["rock", "alternative rock"], release.Genres.Select(g => g.Name)); // rilis lalu release group
        var mix = Assert.Single(track.Relations);
        Assert.Equal("Mixer", mix.Artist.Name);
        Assert.Equal(["medium 2"], mix.Attributes);
        Assert.Empty(release.Relations[0].Attributes);
        var work = Assert.Single(track.Works);
        Assert.Equal("work1", work.Id);
        var composer = Assert.Single(work.Relations);
        Assert.Equal(("composer", "C.", "Composer, The"), (composer.Type, composer.Credit, composer.Artist.SortName));
        Assert.Equal(7, Assert.Single(track.Genres).Count);
        Assert.False(work.Instrumental);
        Assert.False(track.RelationsMissing);
    }

    [Fact]
    public async Task GetRelease_MarksInstrumentalVersions_AndRecordingsWithoutRelations()
    {
        // Versi instrumental: atribut "instrumental" di relasi performance. Rilis dengan lebih dari 500 rekaman: kunci
        // "relations" tidak ada sama sekali di rekamannya.
        const string json = """
            {
              "id": "rel", "title": "Single",
              "media": [{
                "position": 1, "track-count": 2,
                "tracks": [
                  { "id": "t1", "position": 1, "title": "Song (instrumental)", "recording": { "id": "r1", "relations": [
                      { "type": "performance", "target-type": "work", "attributes": ["instrumental"], "work": { "id": "w1", "title": "Song", "relations": [] } }
                  ] } },
                  { "id": "t2", "position": 2, "title": "Song", "recording": { "id": "r2" } }
                ]
              }]
            }
            """;
        var client = new MusicBrainzClient(new HttpClient(new FixedResponse(json)));

        var tracks = (await client.GetReleaseAsync("rel", CancellationToken.None)).Media[0].Tracks;

        Assert.True(Assert.Single(tracks[0].Works).Instrumental);
        Assert.False(tracks[0].RelationsMissing);
        Assert.True(tracks[1].RelationsMissing);
    }

    [Fact]
    public async Task GetRelease_TriesAgainWhenMusicBrainzIsBusy()
    {
        var handler = new BusyThenFixed(busyTimes: 1, ReleaseJson);
        var client = new MusicBrainzClient(new HttpClient(handler));

        var release = await client.GetReleaseAsync("rel", CancellationToken.None);

        Assert.Equal("Album", release.Title);
        Assert.Equal(2, handler.Requests);
    }

    private sealed class BusyThenFixed(int busyTimes, string json) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            if (Requests <= busyTimes)
            {
                var busy = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                busy.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMilliseconds(10));
                return Task.FromResult(busy);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class FixedResponse(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // Semua yang dibutuhkan diminta dalam satu lookup
            Assert.Contains("work-level-rels", request.RequestUri!.Query);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }
}
