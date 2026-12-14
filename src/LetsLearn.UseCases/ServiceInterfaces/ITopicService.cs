using LetsLearn.UseCases.DTOs;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace LetsLearn.UseCases.ServiceInterfaces
{
    public interface ITopicService
    {
        Task<TopicResponse> CreateTopicAsync(string courseId, CreateTopicRequest topicRequest, Guid requesterId, CancellationToken ct = default);
        Task<TopicResponse> UpdateTopicAsync(string courseId, UpdateTopicRequest topicRequest, Guid requesterId, CancellationToken ct = default);
        Task<bool> DeleteTopicAsync(string courseId, Guid id, Guid requesterId, CancellationToken ct = default);
        Task<TopicResponse> GetTopicByIdAsync(Guid id, CancellationToken ct = default);
        Task<SingleQuizReportDTO> GetSingleQuizReportAsync(String courseId, Guid topicId, CancellationToken ct = default);
        Task<SingleAssignmentReportDTO> GetSingleAssignmentReportAsync(String courseId, Guid topicId, CancellationToken ct = default);
        Task<bool> SaveMeetingHistoryAsync(Guid topicId, SaveMeetingHistoryRequest request, Guid requesterId, CancellationToken ct = default);
        Task<int> NotifyStudentsAsync(Guid topicId, Guid requesterId, CancellationToken ct = default);
    }
}
