using LetsLearn.UseCases.DTOs;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace LetsLearn.UseCases.ServiceInterfaces
{
    public interface ISectionService
    {
        Task<SectionResponse> CreateSectionAsync(CreateSectionRequest request, Guid requesterId, CancellationToken ct = default);
        Task<SectionResponse> GetSectionByIdAsync(Guid sectionId, CancellationToken ct = default);
        Task<SectionResponse> UpdateSectionAsync(UpdateSectionRequest request, Guid requesterId, CancellationToken ct = default);
        Task DeleteSectionAsync(Guid sectionId, Guid requesterId, CancellationToken ct = default);
    }
}
