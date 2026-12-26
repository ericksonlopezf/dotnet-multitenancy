// Copyright © Erickson Lopez. MIT License.
using System.Threading.Tasks;

namespace EricksonLopez.MultiTenancy.Showcase;

public interface ILevel
{
    int LevelNumber { get; }
    string Title { get; }
    Task RunAsync();
}
