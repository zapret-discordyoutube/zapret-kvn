<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:ctl="using:Kvn.Ui.Controls">
  <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,12,36,28">
    <PageHeader Title="Обновления" Sub="Подписанные выпуски: установщик проверяется по списку, подписанному ключом проекта">
      <Button Style="{StaticResource PrimaryButton}" Content="Проверить" Command="{Binding Updates.CheckCmd}" IsEnabled="{Binding Updates.Idle}" Padding="20,6"/>
    </PageHeader>
    <Border Style="{StaticResource Card}" Padding="20,16" Margin="0,0,0,14">
      <StackPanel>
        <StackPanel Orientation="Horizontal"><TextBlock Text="Установлена версия " Style="{StaticResource Muted}"/><TextBlock Text="{Binding Updates.CurrentVersion}" FontWeight="SemiBold" Margin="6,0,0,0"/></StackPanel>
        <TextBlock Text="{Binding Updates.Status}" FontSize="16" FontWeight="SemiBold" Margin="0,8,0,0" TextWrapping="Wrap"/>
        <ProgressBar Minimum="0" Maximum="1" Value="{Binding Updates.Progress}" Margin="0,10,0,0" Visibility="{Vis Updates.Busy}"/>
        <TextBlock Text="{Binding Updates.PlanLine}" Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="0,6,0,0"/>
        <ctl:MarkdownView x:Name="NotesView" Markdown="{Binding Updates.Notes}" Margin="0,12,0,0"/>
        <Button Content="Скачать и установить" Command="{Binding Updates.InstallCmd}" IsEnabled="{Binding Updates.Idle}" Visibility="{Vis Updates.HasOffer}" Margin="0,14,0,0" Padding="18,7"/>
      </StackPanel>
    </Border>
    <TextBlock Text="Файл выпуска принимается только вместе со списком, подписанным ключом проекта: подменённый установщик не пройдёт проверку, даже если сервер отдаёт его с подходящей контрольной суммой. Dev-сборки идут отдельной линией и не смешиваются со стабильными." Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="2,0,0,0"/>
  </StackPanel></ScrollViewer>
</UserControl>
