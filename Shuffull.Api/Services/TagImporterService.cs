using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using Nut.Results;
using Shuffull.Core.Models.Enums;
using Shuffull.Core.Tools;
using Shuffull.Api.Configuration;
using Shuffull.Core.Models.Database;
using Shuffull.Core.Persistence;
using Shuffull.Metadata.Models;
using Shuffull.Api.Services.FileStorage;
using System.Threading;

namespace Shuffull.Api.Services
{
    public class TagImporterService : IHostedService
    {
        private readonly IServiceProvider _services;
        private readonly ShuffullFilesConfiguration _fileConfig;

        /// <summary>
        /// The list shipped in Shuffull.Metadata. Tests swap it out to import only the list they give.
        /// </summary>
        internal Func<GenresFile> CanonicalGenres { get; set; } = GenresFile.LoadCanonical;

        public TagImporterService(IConfiguration configuration, IServiceProvider services)
        {
            _services = services;
            _fileConfig = configuration.GetSection(ShuffullFilesConfiguration.FilesConfigurationSection).Get<ShuffullFilesConfiguration>() ?? throw new Exception("File configuration not found.");
        }

        // TODO: improve, seems like itll break if you change around main/sub genres
        // This should probably rebuild the genres every time
        public async Task ImportGenreList(CancellationToken cancellationToken)
        {
            using var scope = _services.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<ShuffullContext>();
            using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            var fileStorageService = scope.ServiceProvider.GetRequiredService<IFileStorageService>();
            var dbGenreRelations = await dbContext.GenreRelations.Include(x => x.MainGenre).Include(x => x.SubGenre).ToListAsync(cancellationToken);
            // Every tag, not just the genres already in a relation: the tagging paths create genres with no relation,
            // and treating those as missing created a second tag of the same name (Shuffull#43). Tag names are unique
            // across types, so a name already used by any tag is never created again.
            var dbTagNames = (await dbContext.Tags.Select(x => x.Name).ToListAsync(cancellationToken)).ToHashSet();
            var downloadResult = await fileStorageService.DownloadSerializableObjectAsync<GenresFile>(_fileConfig.GenresFile, cancellationToken);
            if (downloadResult.IsError)
            {
                throw downloadResult.GetError();
            }
            // The on-disk file is seeded once and then kept (Program.cs), so on its own a genre added to the canonical
            // list in Shuffull.Metadata would never reach a running deployment. Import both: the canonical list, so a
            // pin bump lands its genres, and the file, so local additions still count.
            var genresFile = Merge(CanonicalGenres(), downloadResult.Get());

            // Add new genres
            var genresFileGenres = genresFile.MainGenres.Select(x => x.Name).Concat(genresFile.MainGenres.SelectMany(x => x.SubGenreNames));
            var newGenreNames = genresFileGenres
                .Where(x => !string.IsNullOrEmpty(x) && !dbTagNames.Contains(x))
                .Distinct()
                .ToList();

            foreach (var newGenreName in newGenreNames)
            {
                var newGenre = new Genre()
                {
                    TagId = IdGenerator.Generate(),
                    Name = newGenreName,
                };
                dbContext.Add(newGenre);
            }
            await dbContext.SaveChangesAsync(cancellationToken);

            // Relations
            var allGenres = await dbContext.Genres
                .AsNoTracking()
                .ToListAsync(cancellationToken);
            var genresFileNamePairs = genresFile.MainGenres
                .SelectMany(main => main.SubGenreNames.Select(sub => new { MainGenreName = main.Name, SubGenreName = sub }))
                .Distinct()
                .ToList();

            foreach (var genresFileNamePair in genresFileNamePairs)
            {
                var mainGenre = allGenres.FirstOrDefault(x => x.Name == genresFileNamePair.MainGenreName);
                var subGenre = allGenres.FirstOrDefault(x => x.Name == genresFileNamePair.SubGenreName);

                // Skip relations that already exist, and names held by a tag of another type (a mood called the same
                // as a genre): there is no genre to relate.
                if (mainGenre is null || subGenre is null
                    || dbGenreRelations.Where(x => x.MainGenre.TagId == mainGenre.TagId && x.SubGenre.TagId == subGenre.TagId).Any())
                {
                    continue;
                }

                var genreRelation = new GenreRelation()
                {
                    GenreRelationId = IdGenerator.Generate(),
                    MainGenreId = mainGenre.TagId,
                    SubGenreId = subGenre.TagId,
                };
                dbContext.Add(genreRelation);
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        /// <summary>
        /// Every main genre in either list, each with the sub-genres either list gives it.
        /// </summary>
        internal static GenresFile Merge(GenresFile canonical, GenresFile local)
        {
            var mains = new List<GenresFile.MainGenre>();
            foreach (var main in canonical.MainGenres.Concat(local.MainGenres))
            {
                var existing = mains.FirstOrDefault(m => m.Name == main.Name);
                if (existing is null)
                {
                    mains.Add(new GenresFile.MainGenre { Name = main.Name, SubGenreNames = [.. main.SubGenreNames.Distinct()] });
                    continue;
                }
                existing.SubGenreNames = [.. existing.SubGenreNames.Concat(main.SubGenreNames).Distinct()];
            }
            return new GenresFile { MainGenres = mains };
        }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            await ImportGenreList(cancellationToken);
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }
}
