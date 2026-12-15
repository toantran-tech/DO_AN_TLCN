using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using WashGo.Domain.Entities.Policy;

namespace WashGo.EntityFrameworkCore.Seeding
{
    /// <summary>
    /// Guarantees a terms version in force (EffectiveFrom &lt;= now) in every environment, independent of demo seeding.
    /// Runs after migrations at startup and from the demo seeder. It only ever adds the approved baseline version when no
    /// version is in force — empty table, or only future-dated versions — and never edits or re-dates an existing version
    /// (customers may already have accepted it).
    /// </summary>
    public class TermsPolicyBootstrap : ITransientDependency
    {
        private readonly IRepository<TermsPolicy, Guid> _terms;
        private readonly IUnitOfWorkManager _unitOfWorkManager;
        private readonly ILogger<TermsPolicyBootstrap> _logger;

        public TermsPolicyBootstrap(IRepository<TermsPolicy, Guid> terms, IUnitOfWorkManager unitOfWorkManager, ILogger<TermsPolicyBootstrap> logger)
        {
            _terms = terms;
            _unitOfWorkManager = unitOfWorkManager;
            _logger = logger;
        }

        /// <summary>Returns true when the baseline version was published by this call.</summary>
        public async Task<bool> EnsureCurrentAsync()
        {
            using var uow = _unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
            var now = DateTime.UtcNow;
            if (await _terms.AnyAsync(x => x.EffectiveFrom <= now))
                return false;

            // The baseline keeps its fixed id/version on a fresh database; when that id or version is already taken
            // (only future-dated versions exist), a new id and a distinct version are used instead of touching the row.
            var versions = (await _terms.GetListAsync()).Select(x => x.Version).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var idTaken = await _terms.AnyAsync(x => x.Id == TermsPolicy.DefaultId);
            var version = TermsPolicy.DefaultVersion;
            for (var i = 1; versions.Contains(version); i++)
                version = $"{TermsPolicy.DefaultVersion}-base{(i == 1 ? string.Empty : i.ToString())}";

            await _terms.InsertAsync(new TermsPolicy(idTaken ? Guid.NewGuid() : TermsPolicy.DefaultId)
            {
                Version = version,
                Title = TermsPolicy.DefaultTitle,
                Content = TermsPolicy.DefaultContent,
                TitleEn = TermsPolicy.DefaultTitleEn,
                ContentEn = TermsPolicy.DefaultContentEn,
                EffectiveFrom = versions.Count == 0 ? TermsPolicy.DefaultEffectiveFrom : now,
                CreatedAt = now
            }, autoSave: true);
            await uow.CompleteAsync();
            _logger.LogWarning("No terms version was in force; published baseline terms version {Version}.", version);
            return true;
        }
    }
}
