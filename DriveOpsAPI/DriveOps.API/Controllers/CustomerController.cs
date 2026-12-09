using DriveOps.API.ControllerDtos.Request;
using DriveOps.API.Helpers;
using DriveOps.API.Mappings;
using DriveOps.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DriveOps.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class CustomerController : ControllerBase
    {
        private readonly ICustomerService _customerService;

        public CustomerController(ICustomerService customerService)
        {
            _customerService = customerService;
        }

        [HttpGet]
        [Authorize(Roles = "admin,dispatcher")]
        public async Task<IActionResult> GetAllCustomers(
            [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 100);
            var result = await _customerService.GetCustomersAsync(page, pageSize);
            return Ok(result.MapPage(c => c.ToResponse()));
        }

        [HttpGet("{id:guid}")]
        public async Task<IActionResult> GetCustomerById(Guid id)
        {
            var customer = await _customerService.GetCustomerByIdAsync(id);
            if (customer == null)
                return NotFound();

            if (!User.IsInManagementRole() && customer.KeycloakId != User.GetKeycloakId())
                return Forbid();

            return Ok(customer.ToResponse());
        }

        [HttpGet("keycloak/{keycloakId:guid}")]
        public async Task<IActionResult> GetCustomerByKeycloakId(Guid keycloakId)
        {
            if (!User.IsInManagementRole() && keycloakId != User.GetKeycloakId())
                return Forbid();

            var customer = await _customerService.GetCustomerByKeycloakIdAsync(keycloakId);
            if (customer == null)
                return NotFound();

            return Ok(customer.ToResponse());
        }

        // Self-service onboarding: any authenticated user may create their own customer
        // profile (mobile first-login flow)
        [HttpPost]
        public async Task<IActionResult> CreateCustomer([FromBody] CreateCustomerRequest request)
        {
            // DefaultMapInboundClaims = false keeps the claim name as "sub".
            if (request.KeycloakId != User.GetKeycloakId())
                return StatusCode(403, new { message = "You can only create a customer profile for your own account." });

            // Idempotent: an existing profile is returned as-is rather than
            // creating a duplicate (which the unique KeycloakId index rejects).
            var existing = await _customerService.GetCustomerByKeycloakIdAsync(request.KeycloakId);
            if (existing != null)
                return Ok(existing.ToResponse());

            var customer = await _customerService.CreateCustomerAsync(request.ToApplicationDto());
            return CreatedAtAction(nameof(GetCustomerById), new { id = customer.Id }, customer.ToResponse());
        }

        [HttpPut("{id:guid}")]
        public async Task<IActionResult> UpdateCustomer(Guid id, [FromBody] UpdateCustomerRequest request)
        {
            if (!User.IsInManagementRole())
            {
                var existing = await _customerService.GetCustomerByIdAsync(id);
                if (existing == null)
                    return NotFound();
                if (existing.KeycloakId != User.GetKeycloakId())
                    return Forbid();
            }

            var customer = await _customerService.UpdateCustomerAsync(request.ToApplicationDto(id));
            return Ok(customer.ToResponse());
        }
    }
}
