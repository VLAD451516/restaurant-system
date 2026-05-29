using System.Net.Http.Json;
using System.Net.Http.Headers;
using Blazored.LocalStorage;
using RestaurantSystem.Shared.Dtos;
using Microsoft.AspNetCore.Components.Authorization;

namespace RestaurantSystem.Client.Services
{
    public class ApiService
    {
        private readonly HttpClient _http;
        private readonly ILocalStorageService _localStorage;

        public ApiService(HttpClient http, AuthenticationStateProvider authStateProvider, ILocalStorageService localStorage)
        {
            _http = http;
            _localStorage = localStorage;
        }

        private async Task SetAuthHeader()
        {
            var token = await _localStorage.GetItemAsync<string>("authToken");
            if (!string.IsNullOrEmpty(token))
                _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        private async Task HandleResponse(HttpResponseMessage response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                throw new HttpRequestException(error, null, response.StatusCode);
            }
        }

        public async Task<PagedResult<RestaurantDto>?> GetRestaurantsAsync(int page = 1, string? search = null)
        {
            return await _http.GetFromJsonAsync<PagedResult<RestaurantDto>>($"api/restaurants?pageNumber={page}&searchTerm={search}");
        }

        public async Task<RestaurantDto?> GetRestaurantByIdAsync(int id)
        {
            return await _http.GetFromJsonAsync<RestaurantDto>($"api/restaurants/{id}");
        }

        public async Task<List<MenuItemDto>?> GetMenuItemsAsync(int restaurantId)
        {
            return await _http.GetFromJsonAsync<List<MenuItemDto>>($"api/menuitems/restaurant/{restaurantId}");
        }

        public async Task<AuthResponse?> LoginAsync(LoginRequest request)
        {
            var response = await _http.PostAsJsonAsync("api/account/login", request);
            await HandleResponse(response);
            return await response.Content.ReadFromJsonAsync<AuthResponse>();
        }

        public async Task<AuthResponse?> RegisterAsync(RegisterRequest request)
        {
            var response = await _http.PostAsJsonAsync("api/account/register", request);
            await HandleResponse(response);
            return await response.Content.ReadFromJsonAsync<AuthResponse>();
        }

        public async Task<string?> UploadFileAsync(MultipartFormDataContent content)
        {
            await SetAuthHeader();
            var response = await _http.PostAsync("api/files/upload", content);
            await HandleResponse(response);
            return await response.Content.ReadAsStringAsync();
        }

        public async Task<RestaurantDto?> CreateRestaurantAsync(RestaurantDto dto)
        {
            await SetAuthHeader();
            var response = await _http.PostAsJsonAsync("api/restaurants", dto);
            await HandleResponse(response);
            return await response.Content.ReadFromJsonAsync<RestaurantDto>();
        }

        public async Task<int> ImportFromOsmAsync()
        {
            await SetAuthHeader();
            var response = await _http.PostAsync("api/restaurants/import-from-osm", null);
            await HandleResponse(response);
            return await response.Content.ReadFromJsonAsync<int>();
        }

        public async Task DeleteRestaurantAsync(int id)
        {
            await SetAuthHeader();
            var response = await _http.DeleteAsync($"api/restaurants/{id}");
            await HandleResponse(response);
        }

        public async Task<UserProfileDto?> GetProfileAsync()
        {
            await SetAuthHeader();
            try
            {
                return await _http.GetFromJsonAsync<UserProfileDto>("api/profile");
            }
            catch { return null; }
        }

        public async Task UpdateProfileAsync(UpdateProfileRequest request)
        {
            await SetAuthHeader();
            var response = await _http.PutAsJsonAsync("api/profile", request);
            await HandleResponse(response);
        }

        public async Task AddFavoriteAsync(int restaurantId)
        {
            await SetAuthHeader();
            var response = await _http.PostAsync($"api/profile/favorites/{restaurantId}", null);
            await HandleResponse(response);
        }

        public async Task RemoveFavoriteAsync(int restaurantId)
        {
            await SetAuthHeader();
            var response = await _http.DeleteAsync($"api/profile/favorites/{restaurantId}");
            await HandleResponse(response);
        }
    }
}