using DriveOps.Application.DTOs;
using DriveOps.Application.Interfaces;
using DriveOps.Application.Mappings;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace DriveOps.Application.Services
{
    public class CustomerService : ICustomerService
    {
        private readonly ICustomerRepository _customerRepository;
        private readonly IUnitOfWork _unitOfWork;
        private readonly IValidator<CreateCustomerDto> _createValidator;
        private readonly IValidator<UpdateCustomerDto> _updateValidator;

        public CustomerService(
            ICustomerRepository customerRepository,
            IUnitOfWork unitOfWork,
            IValidator<CreateCustomerDto> createValidator,
            IValidator<UpdateCustomerDto> updateValidator)
        {
            _customerRepository = customerRepository;
            _unitOfWork = unitOfWork;
            _createValidator = createValidator;
            _updateValidator = updateValidator;
        }

        public async Task<CustomerDto?> GetCustomerByIdAsync(Guid customerId)
        {
            var customer = await _customerRepository.GetByIdAsync(customerId);
            return customer?.ToDto();
        }

        public async Task<CustomerDto?> GetCustomerByKeycloakIdAsync(Guid keycloakId)
        {
            var customer = await _customerRepository.GetByKeycloakIdAsync(keycloakId);
            return customer?.ToDto();
        }

        public async Task<PaginatedResult<CustomerDto>> GetCustomersAsync(int page = 1, int pageSize = 50)
        {
            var customers = await _customerRepository.GetAllCustomersAsync(page, pageSize);
            var total = await _customerRepository.CountAllCustomersAsync();
            return new PaginatedResult<CustomerDto>
            {
                Items = customers.Select(c => c.ToDto()).ToList(),
                TotalCount = total,
                Page = page,
                PageSize = pageSize
            };
        }

        public async Task<CustomerDto> CreateCustomerAsync(CreateCustomerDto dto)
        {
            await _createValidator.ValidateAndThrowAsync(dto);

            // Idempotent onboarding: a repeated POST for an account that already
            // has a profile returns the existing row instead of failing on the
            // unique KeycloakId index (previously surfaced as HTTP 500).
            var existing = await _customerRepository.GetByKeycloakIdAsync(dto.KeycloakId);
            if (existing != null)
                return existing.ToDto();

            var customer = dto.ToEntity();
            await _customerRepository.AddAsync(customer);
            try
            {
                await _unitOfWork.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // Concurrent duplicate insert: another request won the race.
                // Read without tracking so the failed Added entity cannot
                // interfere with the lookup.
                var duplicate = await _customerRepository
                    .GetByKeycloakIdAsNoTrackingAsync(dto.KeycloakId);
                if (duplicate != null)
                    return duplicate.ToDto();
                throw;
            }

            return customer.ToDto();
        }

        public async Task<CustomerDto> UpdateCustomerAsync(UpdateCustomerDto dto)
        {
            await _updateValidator.ValidateAndThrowAsync(dto);

            var customer = await _customerRepository.GetByIdAsync(dto.Id)
                ?? throw new KeyNotFoundException($"Customer {dto.Id} not found.");

            if (dto.Name != null) customer.Name = dto.Name;
            if (dto.PhoneNumber != null) customer.PhoneNumber = dto.PhoneNumber;
            if (dto.Email != null) customer.Email = dto.Email;
            if (dto.PreferredPaymentMethod.HasValue) customer.PreferredPaymentMethod = dto.PreferredPaymentMethod;
            customer.UpdatedAt = DateTime.UtcNow;

            await _customerRepository.UpdateAsync(customer);
            await _unitOfWork.SaveChangesAsync();
            return customer.ToDto();
        }
    }
}
