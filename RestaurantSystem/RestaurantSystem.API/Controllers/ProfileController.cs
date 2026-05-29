using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RestaurantSystem.API.Repositories;
using RestaurantSystem.API.Services;
using RestaurantSystem.Shared.Dtos;
using RestaurantSystem.Shared.Entities;
using System.Security.Claims;

namespace RestaurantSystem.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class ProfileController : ControllerBase
    {
        private readonly IRepository<AppUser> _userRepo;
        private readonly IRepository<FavoriteRestaurant> _favRepo;

        public ProfileController(IRepository<AppUser> userRepo, IRepository<FavoriteRestaurant> favRepo)
        {
            _userRepo = userRepo;
            _favRepo = favRepo;
        }

        private int GetUserId()
        {
            var claim = User.FindFirst(ClaimTypes.NameIdentifier) ?? User.FindFirst("nameid") ?? User.FindFirst("sub");
            if (claim != null && int.TryParse(claim.Value, out var id)) return id;
            var allClaims = User.Claims.FirstOrDefault(c => c.Value.All(char.IsDigit));
            return allClaims != null ? int.Parse(allClaims.Value) : 0;
        }

        [HttpGet]
        public async Task<ActionResult<UserProfileDto>> GetProfile()
        {
            var userId = GetUserId();
            var user = await _userRepo.GetByIdAsync(userId);
            if (user == null) return NotFound();

            var favorites = await _favRepo.GetQueryable()
                .Where(f => f.UserId == userId)
                .Include(f => f.Restaurant)
                .ToListAsync();

            return new UserProfileDto
            {
                Id = user.Id,
                Username = user.Username,
                DisplayName = user.DisplayName,
                AvatarPath = user.AvatarPath,
                CreatedAt = user.CreatedAt,
                FavoriteRestaurants = favorites
                    .Where(f => f.Restaurant != null)
                    .Select(f => new RestaurantDto
                    {
                        Id = f.Restaurant!.Id,
                        Name = f.Restaurant.Name,
                        Description = f.Restaurant.Description,
                        Address = f.Restaurant.Address
                    }).ToList()
            };
        }

        [HttpPut]
        public async Task<IActionResult> UpdateProfile(UpdateProfileRequest request)
        {
            var userId = GetUserId();
            var user = await _userRepo.GetByIdAsync(userId);
            if (user == null) return NotFound();

            user.DisplayName = request.DisplayName;
            user.AvatarPath = request.AvatarPath;
            _userRepo.Update(user);
            await _userRepo.SaveChangesAsync();

            return NoContent();
        }

        [HttpPost("favorites/{restaurantId}")]
        public async Task<IActionResult> AddFavorite(int restaurantId)
        {
            var userId = GetUserId();
            var exists = await _favRepo.GetQueryable()
                .AnyAsync(f => f.UserId == userId && f.RestaurantId == restaurantId);
            if (exists) return Ok();

            await _favRepo.AddAsync(new FavoriteRestaurant { UserId = userId, RestaurantId = restaurantId });
            await _favRepo.SaveChangesAsync();
            return Ok();
        }

        [HttpDelete("favorites/{restaurantId}")]
        public async Task<IActionResult> RemoveFavorite(int restaurantId)
        {
            var userId = GetUserId();
            var fav = await _favRepo.GetQueryable()
                .FirstOrDefaultAsync(f => f.UserId == userId && f.RestaurantId == restaurantId);
            if (fav == null) return NotFound();

            _favRepo.Remove(fav);
            await _favRepo.SaveChangesAsync();
            return NoContent();
        }
    }
}