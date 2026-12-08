using ContractsApi.V1.Boundary.Requests;
using ContractsApi.V1.Boundary.Response;
using ContractsApi.V1.Infrastructure;
using ContractsApi.V1.UseCase.Interfaces;
using Hackney.Core.Authorization;
using Hackney.Core.Http;
using Hackney.Core.JWT;
using Hackney.Core.Logging;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using ContractsApi.V1.Infrastructure.Exceptions;
using Hackney.Core.DynamoDb;
using HeaderConstants = ContractsApi.V1.Infrastructure.HeaderConstants;

namespace ContractsApi.V1.Controllers
{
    [ApiController]
    [Route("api/v1/contracts")]
    [Produces("application/json")]
    [ApiVersion("1.0")]

    public class ContractsApiController : BaseController
    {
        private readonly IGetContractByIdUseCase _getContractByIdUseCase;
        private readonly IGetContractsByTargetIdUseCase _getContractsByTargetIdUseCase;
        private readonly IPostNewContractUseCase _postNewContractUseCase;
        private readonly IPatchContractUseCase _patchContractUseCase;
        private readonly ITokenFactory _tokenFactory;
        private readonly IHttpContextWrapper _contextWrapper;

        public ContractsApiController(IGetContractByIdUseCase getContractByIdUseCase, IGetContractsByTargetIdUseCase getContractsByTargetIdUseCase,
            IPostNewContractUseCase postNewContractUseCase, IPatchContractUseCase patchContractUseCase, ITokenFactory tokenFactory,
            IHttpContextWrapper contextWrapper)
        {
            _getContractByIdUseCase = getContractByIdUseCase;
            _getContractsByTargetIdUseCase = getContractsByTargetIdUseCase;
            _postNewContractUseCase = postNewContractUseCase;
            _patchContractUseCase = patchContractUseCase;

            _tokenFactory = tokenFactory;
            _contextWrapper = contextWrapper;
        }

        /// <summary>
        /// Retrieves the contract with the supplied id
        /// </summary>
        /// <response code="200">Successfully retrieved details for the specified ID</response>
        /// <response code="404">No contract information found for the specified ID</response>
        /// <response code="500">Internal server error</response>
        [ProducesResponseType(typeof(ContractResponseObject), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        [HttpGet]
        [Route("{id}")]
        [AllowAccessTo(LegacyMachine = true)]
        [LogCall(LogLevel.Information)]
        public async Task<IActionResult> GetContractById([FromRoute] ContractQueryRequest query)
        {
            var result = await _getContractByIdUseCase.Execute(query).ConfigureAwait(false);
            if (result == null) return NotFound(query.Id);

            var eTag = string.Empty;
            if (result.VersionNumber.HasValue)
                eTag = result.VersionNumber.ToString();

            HttpContext.Response.Headers.Append(HeaderConstants.ETag, EntityTagHeaderValue.Parse($"\"{eTag}\"").Tag);

            return Ok(result);
        }
        /// <summary>
        /// Retrieves assets with the supplied target id
        /// </summary>
        /// <response code="200">Successfully retrieved details for the specified target ID</response>
        /// <response code="404">No contracts found for the specified target ID</response>
        /// <response code="500">Internal server error</response>
        [ProducesResponseType(typeof(PagedResult<ContractResponseObject>), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        [HttpGet]
        [LogCall(LogLevel.Information)]
        public async Task<IActionResult> GetContractsByTargetId([FromQuery] GetContractsQueryRequest query)
        {
            var result = await _getContractsByTargetIdUseCase.Execute(query).ConfigureAwait(false);

            return Ok(result);
        }

        [ProducesResponseType(typeof(ContractResponseObject), StatusCodes.Status201Created)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        [HttpPost]
        [AllowAccessTo(Machine = "create-contract")]
        [LogCall(LogLevel.Information)]
        public async Task<IActionResult> PostNewContract([FromBody] CreateContractRequestObject createContractRequestObject)
        {
            var token = DecodeToken();

            var contract = await _postNewContractUseCase.ExecuteAsync(createContractRequestObject, token).ConfigureAwait(false);
            return Created(new Uri($"api/v1/contracts/{contract.Id}", UriKind.Relative), contract);
        }

        // Smoke test that this ep cannot be reached bcz it's not decorated
        // despite the cognito m2m token having been allowed past authorizer
        [ProducesResponseType(StatusCodes.Status201Created)]
        [HttpPost]
        [Route("smoke-unprotected")]
        [LogCall(LogLevel.Information)]
        public IActionResult PostSmokeUnprotected()
        {
            return Created(
                new Uri("api/v1/contracts/smoke-unprotected", UriKind.Relative),
                new { id = Guid.NewGuid(), message = "smoke-unprotected" });
        }

        // Smoke test that this ep cannot be reached bcz the token has only assumed
        // the create-contract claim, and not this smoke test claim
        [ProducesResponseType(StatusCodes.Status201Created)]
        [HttpPost]
        [Route("smoke-other-machine")]
        [AllowAccessTo(Machine = "smoke-other-contract")]
        [LogCall(LogLevel.Information)]
        public IActionResult PostSmokeOtherMachine()
        {
            return Created(
                new Uri("api/v1/contracts/smoke-other-machine", UriKind.Relative),
                new { id = Guid.NewGuid(), message = "smoke-other-machine" });
        }


        // Irrelevant - needed for mere redeployment
        // but I will give it a test with cognito m2m flow as it should
        // in theory be able to access this
        [ProducesResponseType(StatusCodes.Status200OK)]
        [HttpGet]
        [Route("redeploy-complete")]
        [AllowAnonymous]
        [LogCall(LogLevel.Information)]
        public IActionResult GetRedeployComplete()
        {
            return Ok(new { message = "redeploy complete" });
        }

        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        [HttpPatch]
        [Route("{id}")]
        [AllowAccessTo(User = "bta-all-users")]
        [LogCall(LogLevel.Information)]
        public async Task<IActionResult> PatchContract([FromRoute] Guid id, [FromBody] EditContractRequest contract)
        {
            var bodyText = await HttpContext.Request.GetRawBodyStringAsync().ConfigureAwait(false);
            var ifMatch = GetIfMatchFromHeader();
            var token = DecodeToken();
            var validator = new CustomEditContractValidation();
            var validationResults = validator.Validate(contract);

            if (!validationResults.IsValid)
            {
                return BadRequest(validationResults.ToString());
            }

            try
            {
                var result = await _patchContractUseCase.ExecuteAsync(id, contract, bodyText, token, ifMatch)
                    .ConfigureAwait(false);

                if (result == null) return NotFound();

                return NoContent();
            }
            catch (VersionNumberConflictException e)
            {
                return Conflict(e.Message);
            }
            catch (StartAndHandbackDatesConflictException e)
            {
                return BadRequest(e.Message);
            }
        }

        // Hackney.Core.JWT 3.x dropped ITokenFactory.Create(IHeaderDictionary). Callers must pass the
        // JWT string into DecodeStandardToken. Authorization header StringValues concatenates via ToString().
        // DecodeStandardToken returns null (and logs) for missing/malformed tokens instead of throwing.
        private Token DecodeToken()
        {
            var headers = _contextWrapper.GetContextRequestHeaders(HttpContext);
            return _tokenFactory.DecodeStandardToken(headers["Authorization"]);
        }

        private int? GetIfMatchFromHeader()
        {
            var header = HttpContext.Request.Headers.GetHeaderValue(HeaderConstants.IfMatch);

            if (header == null)
                return null;

            _ = EntityTagHeaderValue.TryParse(header, out var entityTagHeaderValue);

            if (entityTagHeaderValue == null)
                return null;

            var version = entityTagHeaderValue.Tag.Replace("\"", string.Empty);

            if (int.TryParse(version, out var numericValue))
                return numericValue;

            return null;
        }
    }
}
