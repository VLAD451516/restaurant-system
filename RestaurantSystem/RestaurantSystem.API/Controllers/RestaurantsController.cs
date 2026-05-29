using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using RestaurantSystem.API.Repositories;
using RestaurantSystem.Shared.Dtos;
using RestaurantSystem.Shared.Entities;
using System.Text.Json;

namespace RestaurantSystem.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class RestaurantsController : ControllerBase
    {
        private readonly IRepository<Restaurant> _restaurantRepo;
        private readonly IRepository<MenuItem> _menuItemRepo;
        private readonly IMemoryCache _cache;
        private readonly IHttpClientFactory _httpClientFactory;
        private const string CacheKey = "RestaurantsList";

        public RestaurantsController(
            IRepository<Restaurant> restaurantRepo,
            IRepository<MenuItem> menuItemRepo,
            IMemoryCache cache,
            IHttpClientFactory httpClientFactory)
        {
            _restaurantRepo = restaurantRepo;
            _menuItemRepo = menuItemRepo;
            _cache = cache;
            _httpClientFactory = httpClientFactory;
        }

        [HttpGet]
        public async Task<ActionResult<PagedResult<RestaurantDto>>> GetAll(
            [FromQuery] int pageNumber = 1,
            [FromQuery] int pageSize = 10,
            [FromQuery] string? searchTerm = null)
        {
            if (pageNumber == 1 && string.IsNullOrEmpty(searchTerm))
            {
                if (_cache.TryGetValue(CacheKey, out PagedResult<RestaurantDto>? cachedResult))
                    return cachedResult!;
            }

            var query = _restaurantRepo.GetQueryable();

            if (!string.IsNullOrEmpty(searchTerm))
                query = query.Where(r => r.Name.Contains(searchTerm) || r.Description.Contains(searchTerm));

            var totalCount = await query.CountAsync();
            var items = await query
                .Skip((pageNumber - 1) * pageSize)
                .Take(pageSize)
                .Select(r => new RestaurantDto
                {
                    Id = r.Id,
                    Name = r.Name,
                    Description = r.Description,
                    Address = r.Address,
                    ImagePath = r.ImagePath
                })
                .ToListAsync();

            var result = new PagedResult<RestaurantDto>
            {
                Items = items,
                TotalCount = totalCount,
                PageNumber = pageNumber,
                PageSize = pageSize
            };

            if (pageNumber == 1 && string.IsNullOrEmpty(searchTerm))
                _cache.Set(CacheKey, result, TimeSpan.FromMinutes(5));

            return result;
        }

        [HttpGet("{id}")]
        public async Task<ActionResult<RestaurantDto>> GetById(int id)
        {
            var r = await _restaurantRepo.GetByIdAsync(id);
            if (r == null) return NotFound();

            return new RestaurantDto
            {
                Id = r.Id,
                Name = r.Name,
                Description = r.Description,
                Address = r.Address,
                ImagePath = r.ImagePath
            };
        }

        [Authorize]
        [HttpPost]
        public async Task<ActionResult<RestaurantDto>> Create(RestaurantDto dto)
        {
            var r = new Restaurant
            {
                Name = dto.Name,
                Description = dto.Description,
                Address = dto.Address,
                ImagePath = dto.ImagePath
            };

            await _restaurantRepo.AddAsync(r);
            await _restaurantRepo.SaveChangesAsync();
            _cache.Remove(CacheKey);

            dto.Id = r.Id;
            return CreatedAtAction(nameof(GetById), new { id = r.Id }, dto);
        }

        [Authorize]
        [HttpPost("import-from-osm")]
        public async Task<ActionResult<int>> ImportFromOsm()
        {
            var query = @"
                [out:json][timeout:25];
                area[name=""Новороссийск""]->.searchArea;
                (
                  node[""amenity""=""restaurant""](area.searchArea);
                  node[""amenity""=""cafe""](area.searchArea);
                  node[""amenity""=""fast_food""](area.searchArea);
                );
                out body;";

            var client = _httpClientFactory.CreateClient();
            client.DefaultRequestHeaders.Add("User-Agent", "RestaurantSystem/1.0");

            var content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("data", query)
            });

            var response = await client.PostAsync("https://overpass-api.de/api/interpreter", content);
            if (!response.IsSuccessStatusCode)
                return BadRequest("Не удалось получить данные из OpenStreetMap");

            var json = await response.Content.ReadAsStringAsync();
            var doc = JsonDocument.Parse(json);
            var elements = doc.RootElement.GetProperty("elements");

            int count = 0;
            foreach (var element in elements.EnumerateArray())
            {
                var tags = element.TryGetProperty("tags", out var t) ? t : default;
                if (tags.ValueKind == JsonValueKind.Undefined) continue;

                var name = tags.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (string.IsNullOrEmpty(name)) continue;

                var exists = await _restaurantRepo.GetQueryable().AnyAsync(r => r.Name == name);
                if (exists) continue;

                var street = tags.TryGetProperty("addr:street", out var s) ? s.GetString() : "";
                var houseNumber = tags.TryGetProperty("addr:housenumber", out var h) ? h.GetString() : "";
                var address = $"{street} {houseNumber}".Trim();
                if (string.IsNullOrEmpty(address)) address = "Новороссийск";

                var amenity = tags.TryGetProperty("amenity", out var a) ? a.GetString() : "restaurant";
                var description = amenity switch
                {
                    "cafe" => "Кафе",
                    "fast_food" => "Фастфуд",
                    _ => "Ресторан"
                };

                var cuisine = tags.TryGetProperty("cuisine", out var c) ? c.GetString() : null;
                if (!string.IsNullOrEmpty(cuisine))
                    description += $" • {cuisine}";

                var restaurant = new Restaurant
                {
                    Name = name,
                    Description = description,
                    Address = address
                };

                await _restaurantRepo.AddAsync(restaurant);
                count++;
            }

            await _restaurantRepo.SaveChangesAsync();
            _cache.Remove(CacheKey);

            return Ok(count);
        }

        [Authorize]
        [HttpPost("generate-menus")]
        public async Task<ActionResult<int>> GenerateMenus()
        {
            var restaurants = await _restaurantRepo.GetQueryable().ToListAsync();
            int totalAdded = 0;

            foreach (var restaurant in restaurants)
            {
                var oldItems = await _menuItemRepo.GetQueryable()
                    .Where(m => m.RestaurantId == restaurant.Id)
                    .ToListAsync();

                foreach (var item in oldItems)
                    _menuItemRepo.Remove(item);

                var menuItems = GenerateMenuForRestaurant(restaurant);
                foreach (var item in menuItems)
                {
                    item.RestaurantId = restaurant.Id;
                    await _menuItemRepo.AddAsync(item);
                    totalAdded++;
                }
            }

            await _menuItemRepo.SaveChangesAsync();
            _cache.Remove(CacheKey);

            return Ok(totalAdded);
        }

        private List<MenuItem> GenerateMenuForRestaurant(Restaurant restaurant)
        {
            var items = new List<MenuItem>();
            var desc = restaurant.Description.ToLower();

            if (desc.Contains("фастфуд") || desc.Contains("fast_food"))
            {
                items.AddRange(new[]
                {
                    new MenuItem { Name = "Бургер классический", Description = "Говядина, сыр, овощи, соус", Price = 250 },
                    new MenuItem { Name = "Чизбургер", Description = "С двойным сыром", Price = 280 },
                    new MenuItem { Name = "Двойной бургер", Description = "Двойная котлета", Price = 350 },
                    new MenuItem { Name = "Картофель фри", Description = "Большая порция", Price = 150 },
                    new MenuItem { Name = "Наггетсы", Description = "10 шт", Price = 220 },
                    new MenuItem { Name = "Куриные крылышки", Description = "Острые", Price = 280 },
                    new MenuItem { Name = "Кока-кола", Description = "0.5 л", Price = 120 },
                    new MenuItem { Name = "Спрайт", Description = "0.5 л", Price = 120 },
                    new MenuItem { Name = "Милкшейк клубничный", Description = "Большой", Price = 180 },
                    new MenuItem { Name = "Донат шоколадный", Description = "Свежий", Price = 110 }
                });
            }
            else if (desc.Contains("кафе") || desc.Contains("cafe"))
            {
                items.AddRange(new[]
                {
                    new MenuItem { Name = "Капучино", Description = "Классический", Price = 180 },
                    new MenuItem { Name = "Латте", Description = "С ванильным сиропом", Price = 190 },
                    new MenuItem { Name = "Эспрессо", Description = "Двойной", Price = 160 },
                    new MenuItem { Name = "Круассан с шоколадом", Description = "Свежая выпечка", Price = 150 },
                    new MenuItem { Name = "Салат Цезарь", Description = "С курицей", Price = 320 },
                    new MenuItem { Name = "Чай черный с лимоном", Description = "Большая чашка", Price = 100 },
                    new MenuItem { Name = "Чизкейк", Description = "Нью-Йорк", Price = 250 },
                    new MenuItem { Name = "Брускетта", Description = "С томатами", Price = 210 },
                    new MenuItem { Name = "Макарон ассорти", Description = "6 шт", Price = 280 }
                });
            }
            else // Обычный ресторан
            {
                items.AddRange(new[]
                {
                    new MenuItem { Name = "Борщ", Description = "Украинский с сметаной", Price = 220 },
                    new MenuItem { Name = "Салат Оливье", Description = "Классический", Price = 250 },
                    new MenuItem { Name = "Греческий салат", Description = "С фетой", Price = 280 },
                    new MenuItem { Name = "Шашлык свиной", Description = "300г", Price = 450 },
                    new MenuItem { Name = "Стейк рибай", Description = "Средней прожарки", Price = 650 },
                    new MenuItem { Name = "Паста Карбонара", Description = "С беконом", Price = 380 },
                    new MenuItem { Name = "Паста Болоньезе", Description = "С мясным соусом", Price = 370 },
                    new MenuItem { Name = "Тирамису", Description = "Домашний", Price = 220 },
                    new MenuItem { Name = "Наполеон", Description = "Классический", Price = 250 },
                    new MenuItem { Name = "Утка по-пекински", Description = "Порция", Price = 520 }
                });
            }

            return items;
        }

        [Authorize]
        [HttpPut("{id}")]
        public async Task<IActionResult> Update(int id, RestaurantDto dto)
        {
            var r = await _restaurantRepo.GetByIdAsync(id);
            if (r == null) return NotFound();

            r.Name = dto.Name;
            r.Description = dto.Description;
            r.Address = dto.Address;
            r.ImagePath = dto.ImagePath;

            _restaurantRepo.Update(r);
            await _restaurantRepo.SaveChangesAsync();
            _cache.Remove(CacheKey);

            return NoContent();
        }

        [Authorize]
        [HttpDelete("{id}")]
        public async Task<IActionResult> Delete(int id)
        {
            var r = await _restaurantRepo.GetByIdAsync(id);
            if (r == null) return NotFound();

            _restaurantRepo.Remove(r);
            await _restaurantRepo.SaveChangesAsync();
            _cache.Remove(CacheKey);

            return NoContent();
        }
    }
}